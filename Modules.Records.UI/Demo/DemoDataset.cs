using System.Globalization;
using System.Reflection;
using MediatR;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.CloseArrest;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Arrests.Commands.FinalizeArrest;
using Modules.Records.Application.Arrests.Commands.OpenArrest;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Arrests.Tracking;
using Modules.Records.Application.Charges.Commands.CorrectChargeCodes;
using Modules.Records.Application.Charges.Commands.ImportDpsNibrsMapping;
using Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes;
using Modules.Records.Application.Charges.Commands.SeedCharges;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Commands.IssueCitation;
using Modules.Records.Application.Citations.Commands.ReleaseCitationLock;
using Modules.Records.Application.Citations.Commands.AcquireCitationLock;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Commands.SoftDeleteCitation;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.OpenIncident;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Locations.Commands.AcquireLocationLock;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Application.Locations.Commands.ReleaseLocationLock;
using Modules.Records.Application.Locations.Commands.SaveLocation;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.ReleaseNameLock;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Picklists.Commands.ConvertLegacyDescriptorCodes;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.ValueObjects;
using Location = Modules.Records.Domain.Entities.Location;
using OfficerOfRecordRoles = Modules.Records.Domain.Entities.OfficerOfRecordRoles;
using Modules.Records.UI.Helpers;
using Modules.Records.UI.Services;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Curated sample data for the public demo agency: a small, coherent set of
/// people, places, incidents, arrests and citations that reference each other
/// the way real records do (a suspect's arrest is linked to the incident, a
/// repeat subject shows up across several records, and so on).
///
/// Everything is written through the application's own MediatR commands while
/// signed in as the demo admin, or for the reports, arrests and citations as the demo
/// officer whose they are (<see cref="DemoOfficers"/>), so the data goes through the same validation,
/// domain rules, audit stamps and read-model projections as data a user enters.
///
/// Runs once per demo jurisdiction: it is skipped as soon as any Name exists
/// there. Each record is created independently, so one failure is logged and
/// the rest still seed.
/// </summary>
internal static partial class DemoDataset
{
    private const string City = "Plano";
    private const string StateCode = "TX";
    private const string Zip = "75074";

    /// <summary>Record numbers the previous, minimal seeder used. Replaced by this dataset.</summary>
    private static readonly string[] LegacyIncidentNums = ["DEMO-2026-001", "DEMO-2026-002", "DEMO-2026-003", "DEMO-2026-004"];
    private static readonly string[] LegacyArrestNums = ["DEMO-AR-2026-001", "DEMO-AR-2026-002"];
    private static readonly string[] LegacyCitationNums = ["DEMO-CT-2026-001", "DEMO-CT-2026-002"];

    /// <returns>Whether the dataset was seeded now, on a database that had none: the year of history (<see cref="SeedHistoryAsync"/>) is for that case only.</returns>
    public static async Task<bool> SeedAsync(
        IServiceProvider sp,
        ApplicationUser actor,
        Guid jurisdictionId,
        Guid agencyId,
        ILogger logger,
        bool withHistory = false)
    {
        await DemoSeederSignIn.SignInAsync(sp, actor);

        var db = sp.GetRequiredService<AppDbContext>();

        // Runs on every start (idempotent), so existing demo databases get it too.
        try
        {
            await EnsureAgencyConfigurationAsync(sp, db, jurisdictionId, agencyId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not apply the demo agency configuration.");
        }

        await ApplyDemoModulesSafelyAsync(sp, logger, switchOff: false);

        try
        {
            await RelocateLegacyPlacesAsync(sp, db, jurisdictionId, logger);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not move the seeded locations to their current coordinates.");
        }

        // Charges are seeded once, so databases seeded before the NIBRS code corrections
        // still hold the old codes. Fix those rows in place on every start (idempotent).
        try
        {
            // The demo agency is a Texas agency (AgencyState is seeded as TX).
            var path = ChargeSeedFile.Locate(sp.GetRequiredService<IWebHostEnvironment>(), UsStates.Texas);
            if (path is not null)
            {
                var corrected = await sp.GetRequiredService<ISender>()
                    .Send(new CorrectChargeCodesCommand(await File.ReadAllTextAsync(path)));
                if (corrected > 0)
                    logger.LogInformation("Demo dataset: corrected NIBRS codes on {Count} seeded charge(s).", corrected);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not correct the seeded charge codes.");
        }

        // Databases seeded before the NCIC descriptor defaults hold the old test-data page's race,
        // hair and eye codes. Move names to the NCIC codes and retire the old items, so the
        // lists do not show both (idempotent, on every start).
        try
        {
            var converted = await sp.GetRequiredService<ISender>().Send(new ConvertLegacyDescriptorCodesCommand());
            if (converted > 0)
                logger.LogInformation("Demo dataset: moved {Count} name(s) to the NCIC race, hair and eye codes.", converted);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not convert the legacy race, hair and eye codes.");
        }

        // Real Texas charges: import the DPS offense code list once (existing demo databases too).
        // The charges.tx.json rows stay beside it: the generic rows the demo stories name and Class C
        // citations the DPS list does not itemise, but also a few rows the DPS list does itemise, such as
        // the two fraud rows with their DPS codes (#210). Those show twice in pickers, here and in any
        // agency that seeded charges.tx.json and also imported the DPS list.
        try
        {
            var path = DpsOffenseCodeSeedFile.Locate(sp.GetRequiredService<IWebHostEnvironment>(), DpsOffenseCodeSeedFile.FileName);
            if (path is not null && !await db.Charges.AnyAsync(c => c.DpsListVersion != null))
            {
                var result = await sp.GetRequiredService<ISender>()
                    .Send(new ImportDpsOffenseCodesCommand(await File.ReadAllBytesAsync(path)));
                logger.LogInformation(
                    "Demo dataset: imported DPS offense code list version {Version} ({Added} charges, effective {EffectiveFrom:yyyy-MM-dd}).",
                    result.Version, result.Added, result.EffectiveFrom);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not import the DPS offense code list.");
        }

        // NIBRS codes for the DPS rows: apply the Texas UCR Offense Code Table once.
        try
        {
            var path = DpsOffenseCodeSeedFile.Locate(sp.GetRequiredService<IWebHostEnvironment>(), DpsOffenseCodeSeedFile.NibrsMappingFileName);
            if (path is not null &&
                await db.Charges.AnyAsync(c => c.DpsListVersion != null) &&
                !await db.Charges.AnyAsync(c => c.DpsListVersion != null && c.NibrsMappingKind != null))
            {
                var result = await sp.GetRequiredService<ISender>()
                    .Send(new ImportDpsNibrsMappingCommand(await File.ReadAllBytesAsync(path)));
                logger.LogInformation(
                    "Demo dataset: applied the Texas UCR Offense Code Table ({Sheet}): {Mapped} charges mapped to NIBRS, {Conflicts} not applied.",
                    result.SheetName, result.Mapped, result.Conflicts.Count);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not import the Texas UCR Offense Code Table.");
        }

        if (await db.Names.IgnoreQueryFilters().AnyAsync(n => n.JurisdictionId == jurisdictionId))
        {
            // Databases seeded before records release get its requests here (roadmap 1.19), before the cases, so the report
            // it adds is opened with its case on the same start.
            await DemoRelease.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // The agency's own role, so the roles screens show one (roadmap 1.3R PR 3a), and the dispatchers' starting screen (3.11 PR 11).
            await DemoRoles.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // The media blotter and public statistics (roadmap 1.21): visitors prepare and issue them.
            await DemoPublicOutputs.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // Databases seeded before case management get their cases here.
            await EnsureCasesSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // A backup officer's supplement on the closed taproom report, written from the incident (post-MVP item 3, PR 2).
            await DemoSupplements.EnsureSafelyAsync(sp, db, agencyId, logger);
            // Databases seeded before citations had to carry a court, officer and appearance (issue #124).
            await CompleteSeededCitationsSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // The organizations (roadmap 1.13): the reports' businesses and one of each kind, before the NIBRS segments.
            await DemoOrganizations.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            await DemoNibrs.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            await DemoProperty.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            await DemoVehicles.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            // Two hazard notes on places, one due for review (roadmap 1.12 PR 7).
            await DemoPremiseNotes.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            await DemoProtectionOrders.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            await DemoWarrants.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // Patrol's field contacts, one of them the stop a seeded citation was written on (roadmap 1.17 PR 4b).
            await DemoFieldContacts.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // A juvenile at the processing office (post-MVP item 6), after the weeks' arrests, which keep their record numbers.
            await DemoJuvenileCustody.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // A family violence report with its section begun (post-MVP item 7), after the weeks' records for the same reason.
            await DemoFamilyViolence.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // One person entered twice, for the possible duplicate names queue: the last name, so the others keep their record numbers.
            await DemoDuplicateNames.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            // The simulated dispatch system's connections (roadmap 1G.0 PR 10); its calls come once the host runs.
            await DemoInterfaces.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            await DemoNibrsReports.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // Its first submission, answered, after the report states it records an acceptance on (roadmap 1.15).
            await DemoNibrsSubmissions.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            await DemoMugshots.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            // The seeded files (roadmap 1.8 PR 8b): the case's, on a database seeded before them; its approved reports take
            // theirs only after the nightly reset.
            await DemoAttachments.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            await DemoNarrativeTemplates.EnsureSafelyAsync(db, jurisdictionId, agencyId, logger);
            // A field of the agency's own on its incidents (roadmap 4.11), and the switch that lets the demo alone have any.
            await DemoAddedFields.EnsureSafelyAsync(db, jurisdictionId, agencyId, logger);
            // The seeded property taken into evidence, with its chains, and the visitor's evidence grants (roadmap 1.11): after
            // the property, before the modules are switched off. The module was switched back on before seeding (it has its
            // screens), so a database that was not reset gets its evidence now; only where Demo:DisabledModules lists it are
            // just the grants written, and the evidence waits.
            await DemoEvidence.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // The agency's districts and beats (roadmap 1.12 PR 5b); the host's worker places the locations in them.
            await DemoAreas.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            // The simulated jail's connection and rule (roadmap 1G.0 PR 15). Last: the rule sends every arrest changed after it.
            await DemoCountyJail.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            await ApplyDemoModulesSafelyAsync(sp, logger);
            return false;
        }

        // The hidden modules are switched off even if a seeding step throws, so the public demo never shows them.
        try
        {
            var seeder = new Seeder(sp, db, logger) { WithHistory = withHistory };
            await seeder.RunAsync();

            // On a fresh database the configuration step above ran before any incidents existed.
            try
            {
                await EnsureIncidentCounterAsync(db, jurisdictionId, agencyId);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not continue the incident number sequence.");
            }

            // The NIBRS segments, the property and the vehicles are part of the original reports, so they go in while the reports are
            // drafts: an approved report changes only in an amendment (roadmap 1.1 PR 3), and the demo shows none. Then
            // the reports are approved, closed or submitted, and the opened ones get their cases. The organizations go first
            // (roadmap 1.13), so a business victim can be linked to its organization while its report is a draft.
            await DemoOrganizations.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            await DemoNibrs.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            await DemoProperty.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            await DemoVehicles.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            // Two hazard notes on places, one due for review (roadmap 1.12 PR 7).
            await DemoPremiseNotes.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            // The reports' files too (roadmap 1.8 PR 8b): a report waiting for review or approved takes none outside an amendment.
            await DemoAttachments.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            await seeder.FinishAsync();
            // Records release (roadmap 1.19): a report of its own, approved, so it comes before the cases are opened.
            await DemoRelease.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // The agency's own role, so the roles screens show one (roadmap 1.3R PR 3a), and the dispatchers' starting screen (3.11 PR 11).
            await DemoRoles.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // The media blotter and public statistics (roadmap 1.21): visitors prepare and issue them.
            await DemoPublicOutputs.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            await EnsureCasesSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // A backup officer's supplement on the closed taproom report, written from the incident and waiting for review
            // (post-MVP item 3, PR 2): after the reports are closed, before the state's acceptance is recorded.
            await DemoSupplements.EnsureSafelyAsync(sp, db, agencyId, logger);
            await DemoProtectionOrders.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            await DemoWarrants.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // Patrol's field contacts, one of them the stop a seeded citation was written on (roadmap 1.17 PR 4b).
            await DemoFieldContacts.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // A juvenile at the processing office (post-MVP item 6), after the weeks' arrests, which keep their record numbers.
            await DemoJuvenileCustody.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // A family violence report with its section begun (post-MVP item 7), after the weeks' records for the same reason.
            await DemoFamilyViolence.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // One person entered twice, for the possible duplicate names queue: the last name, so the others keep their record numbers.
            await DemoDuplicateNames.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            // The simulated dispatch system's connections (roadmap 1G.0 PR 10); its calls come once the host runs.
            await DemoInterfaces.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // Last: the state accepts only opened reports, and a case closed as cleared would change one.
            await DemoNibrsReports.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // The agency's first NIBRS submission, answered, after the report states it records an acceptance on (roadmap 1.15).
            await DemoNibrsSubmissions.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            await DemoMugshots.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            // The case's file, now that the cases are opened (the reports' went in before their approval, above).
            await DemoAttachments.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            await DemoNarrativeTemplates.EnsureSafelyAsync(db, jurisdictionId, agencyId, logger);
            // A field of the agency's own on its incidents (roadmap 4.11), and the switch that lets the demo alone have any.
            await DemoAddedFields.EnsureSafelyAsync(db, jurisdictionId, agencyId, logger);
            // The seeded property taken into evidence, with its chains, and the visitor's evidence grants (roadmap 1.11): after the
            // property and the reports' approval, before the hidden modules are switched off below.
            await DemoEvidence.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);
            // The agency's districts and beats (roadmap 1.12 PR 5b); the host's worker places the locations in them.
            await DemoAreas.EnsureSafelyAsync(sp, db, jurisdictionId, logger);
            // The simulated jail's connection and rule (roadmap 1G.0 PR 15). Last: the rule sends every arrest changed after it.
            await DemoCountyJail.EnsureSafelyAsync(sp, db, jurisdictionId, agencyId, logger);

            logger.LogInformation(
                "Demo dataset seeded for agency {AgencyId}: {Locations} locations, {Names} names, {Incidents} incidents, {Arrests} arrests, {Citations} citations ({Failures} step(s) failed).",
                agencyId, seeder.Locations.Count, seeder.Names.Count, seeder.Incidents.Count,
                seeder.Arrests.Count, seeder.Citations.Count, seeder.Failures);
        }
        finally
        {
            await ApplyDemoModulesSafelyAsync(sp, logger);
        }

        return true;
    }

    // Modules hidden from the demo (roadmap 1.3). Switched off only after every seeding step, because a switched-off
    // module takes its permissions from the demo admin too: seeding first keeps its records in the dataset, so removing
    // the key brings the module back with its data. Before seeding (switchOff: false) only the modules no longer listed
    // are switched back on. The keys were checked at start-up.
    private static async Task ApplyDemoModulesSafelyAsync(IServiceProvider sp, ILogger logger, bool switchOff = true)
    {
        try
        {
            var disabled = DemoModules.Disabled(sp.GetRequiredService<IConfiguration>()[DemoModules.ConfigKey]);
            await DemoModules.ApplyAsync(sp.GetRequiredService<ISender>(), disabled, switchOff);
        }
        catch (Exception ex)
        {
            // An error, not a warning: a module meant to be hidden from the public demo is still showing.
            logger.LogError(ex, "Demo dataset: could not apply {Key}; the modules it lists may still be showing.", DemoModules.ConfigKey);
        }
    }

    private static async Task EnsureCasesSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        try
        {
            await DemoCases.EnsureCasesAsync(sp, db, jurisdictionId, agencyId, logger);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not open the demo cases.");
        }
    }

    // ------------------------------------------------------------------
    // Agency configuration (issue #99)
    // ------------------------------------------------------------------

    /// <summary>
    /// The demo agency's ORI (NIBRS DE 1). It has a Texas ORI's shape, TX and seven letters and digits as in DPS's
    /// TXDPS0000, so it passes the NIBRS check (nine letters and digits; error 059, the state's code first), and is
    /// fictional on its face: "DEMO" names it, and it is not county-numbered (TX, a county number, the agency's) as a real
    /// agency's ORI could be. It replaced TX0000000, which read as a placeholder.
    /// </summary>
    internal const string DemoOri = "TXDEMO000";

    /// <summary>The ORI the demo seeded before <see cref="DemoOri"/>.</summary>
    internal const string PlaceholderOri = "TX0000000";

    /// <summary>
    /// Settings a working department would have. Without them Generate produced "2026-000001" next to seeded
    /// numbers like "26-004102". Only keys that are missing are written, so an admin's later changes are kept.
    /// </summary>
    internal static readonly (string Key, string Value)[] AgencyConfiguration =
    [
        (ConfigurationKeys.IncidentFormat, "yy-xxxxxx"),
        (ConfigurationKeys.TimeZoneId, ConfigurationKeys.DefaultTimeZoneId),
        // A Texas agency: the UTC citation print, DPS offense code list and Texas filing statement apply.
        (ConfigurationKeys.AgencyState, UsStates.Texas),
        // NIBRS DE 1, so the demo's NIBRS check does not report error 101 on every incident (see DemoOri).
        (ConfigurationKeys.AgencyOri, DemoOri),
        (ConfigurationKeys.NarrativeLockTimeoutSeconds, "3600"),
        (ConfigurationKeys.MapStartCoordinates, "33.0200,-96.6990"),
        // Settings at their recommended default are not written: the settings page lists every setting with its
        // default (roadmap 1.26), and a stored copy of the default would pin it.
        (ConfigurationKeys.CaseIntakeMode, CaseIntakeModes.Queue),
        // Far shorter than a real agency's month, so the demo dataset (two weeks deep) has a quiet case to show.
        (ConfigurationKeys.CaseStalledAfterDays, "4"),
        // A week rather than a month, for the same reason: the active case owes a progress supplement.
        (ConfigurationKeys.CaseSupplementIntervalDays, "7"),
        // Investigators ask; a sergeant approves. The demo agency has enough supervisors for that.
        (ConfigurationKeys.CaseClosureApproval, CaseClosureApprovalModes.Supervisor),
        // The prosecutor's intake deadline for a defendant in custody; unanswered checklist items warn.
        (ConfigurationKeys.CaseFilingInCustodyDays, "3"),
        (ConfigurationKeys.CaseFilingChecklistMode, CaseFilingChecklistModes.Warn),
        // Report review (roadmap 1.1): self-approval, because every demo visitor works alone, and one who enters as a
        // supervisor could otherwise never open a report they wrote. The report types stay at the recommended default (not written, so not
        // pinned). The seeded submissions give a visitor someone else's reports to approve or return.
        (ConfigurationKeys.ReportApprovalMode, ReportApprovalModes.SelfApproval),
        // Where to make a compliment or complaint, printed on the Texas citation (CCP art. 2B.0053(b)(4)). Made up so that
        // none can be used: 555-0100 is a number set aside for fiction, ZIP code 00000 is no post office's, and the
        // .example domain never resolves.
        (ConfigurationKeys.CitationComplaintPhone, "972-555-0100"),
        (ConfigurationKeys.CitationComplaintMailingAddress, "Office of Professional Standards, 100 Example Street, Demo City, TX 00000"),
        (ConfigurationKeys.CitationComplaintEmail, "compliments.complaints@police.example"),
        // Hot spots (roadmap 2.8): the demo writes about ten reports a month, so at the recommended 250 m, 28 days and 5
        // records no square ever showed. A real agency's month fills them.
        (ConfigurationKeys.HotSpotCellMeters, "400"),
        (ConfigurationKeys.HotSpotWindowDays, "90"),
        (ConfigurationKeys.HotSpotMinimumCount, "3"),
    ];

    /// <summary>
    /// Settings whose seeded value has since changed. A stored value that still equals the old seed was never
    /// edited by an admin, so it is moved to the new seed; anything else is left alone.
    /// </summary>
    private static readonly (string Key, string OldValue)[] ReplacedConfigurationSeeds =
    [
        // The demo used to sit in an empty field south of Austin; it now centres on downtown Plano.
        (ConfigurationKeys.MapStartCoordinates, "30.0680,-97.9400"),
        // An ORI change does not mark accepted NIBRS reports changed (NibrsReportFingerprint leaves DE 1 out), so a report
        // state recorded under the placeholder keeps its status, and its keys, until the nightly reset reseeds it.
        (ConfigurationKeys.AgencyOri, PlaceholderOri),
    ];

    private static async Task EnsureAgencyConfigurationAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId)
    {
        var sender = sp.GetRequiredService<ISender>();
        // Deleted rows count as existing: an admin who deleted a setting meant it.
        var existing = await db.AgencyConfigurations.IgnoreQueryFilters()
            .Where(c => c.AgencyId == agencyId)
            .Select(c => new { c.Key, c.Value, c.IsDeleted })
            .ToListAsync();

        foreach (var (key, value) in AgencyConfiguration)
        {
            if (!existing.Any(c => c.Key == key))
            {
                await sender.Send(new SetAgencyConfigurationCommand(key, value));
                continue;
            }

            var isUntouchedOldSeed = existing.Any(c => c.Key == key && !c.IsDeleted &&
                ReplacedConfigurationSeeds.Any(r => r.Key == key && r.OldValue == c.Value));
            if (isUntouchedOldSeed)
                await sender.Send(new SetAgencyConfigurationCommand(key, value));
        }

        await EnsureIncidentCounterAsync(db, jurisdictionId, agencyId);
    }

    /// <summary>
    /// Continues this year's incident sequence after the highest "yy-NNNNNN" number already in the agency, of any year, so the
    /// next generated number follows the seeded ones (26-004596 after 26-004595, and 27-004596 once the year has turned) instead of
    /// starting at 000001. The seeded numbers keep their year, and the tour, the crawl and the tests find a generated report by its sequence.
    /// </summary>
    private static async Task EnsureIncidentCounterAsync(AppDbContext db, Guid jurisdictionId, Guid agencyId)
    {
        // The agency's year, as the numbers themselves have (RecordNumbers.TakeNextAsync).
        var year = AgencyLocalTime.FromUtc(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(ConfigurationKeys.DefaultTimeZoneId)).Local.Year;
        var numbers = await db.Incidents.IgnoreQueryFilters()
            .Where(i => i.AgencyId == agencyId && i.IncidentNum.Length == 9 && i.IncidentNum.Substring(2, 1) == "-")
            .Select(i => i.IncidentNum)
            .ToListAsync();

        var highest = numbers
            .Select(n => long.TryParse(n.AsSpan(3), out var seq) ? seq : 0)
            .DefaultIfEmpty(0)
            .Max();
        if (highest == 0)
            return;

        var counter = await db.AgencySequenceCounters.FirstOrDefaultAsync(c =>
            c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId &&
            c.CounterKey == ConfigurationKeys.IncidentFormat && c.Year == year);
        if (counter is null)
        {
            counter = new AgencySequenceCounter(jurisdictionId, agencyId, ConfigurationKeys.IncidentFormat, year);
            db.AgencySequenceCounters.Add(counter);
        }

        if (counter.EnsureAtLeast(highest) || db.Entry(counter).State == EntityState.Added)
            await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------------
    // Data
    // ------------------------------------------------------------------

    /// <param name="CrossStreet">The second street of an intersection, which has no number, unit or name (roadmap 1.12).</param>
    private sealed record PlaceSeed(
        string Key, string? Number, string Street, string? StreetType, string? PlaceName,
        double Lat, double Lng, string? Apt = null, string? PreDirection = null, string? OtherName = null,
        string? CrossStreet = null, string? CrossStreetType = null)
    {
        public string Kind => CrossStreet is null ? LocationKinds.Address : LocationKinds.Intersection;

        /// <summary>"600 W 15th St", or "15th St &amp; K Ave".</summary>
        public string StreetLine
        {
            get
            {
                var street = string.Join(' ', new[] { Number, PreDirection, Street, StreetType }.Where(x => !string.IsNullOrEmpty(x)));
                return CrossStreet is null ? street : $"{street} & {CrossStreet} {CrossStreetType}";
            }
        }
    }

    private sealed record PersonSeed(
        string Key, string Last, string First, string? Middle, string Sex, string Race, string Ethnicity,
        DateTime Dob, int Height, int Weight, string Hair, string Eyes, string? Dl,
        string? HomeKey, string? Phone);

    /// <param name="SubmitForReview">A draft submitted for supervisor review (roadmap 1.1), waiting for a visitor to approve or return it.</param>
    /// <param name="Times">
    /// When it occurred and was reported, as times of day in the demo agency's zone on the date <paramref name="Ago"/> falls
    /// on (post-MVP item 2). Left out, it occurred at <paramref name="Ago"/> and was reported twenty minutes later.
    /// </param>
    /// <param name="Persons">Who is on the report (<see cref="People"/>), each in a <c>NameInvolvementRole</c>, as the narrative tells it.</param>
    private sealed record IncidentSeed(
        string Key, string Num, string Cfs, string Summary, string PlaceKey, TimeSpan Ago,
        string[] Charges, string Narrative, RecordStatus Status, bool SubmitForReview = false, SeedTimes? Times = null,
        (string PersonKey, string Role)[]? Persons = null);

    /// <summary>A seeded incident's times of day (<see cref="IncidentSeed.Times"/>): occurred from, to, and reported.</summary>
    private sealed record SeedTimes(TimeOnly From, TimeOnly? To, TimeOnly Reported);

    /// <param name="Finalize">Finalized and left open (post-MVP item 1, PR 2): the arrest a served warrant is linked to (<see cref="DemoWarrants"/>).</param>
    private sealed record ArrestSeed(
        string Key, string PersonKey, string IncidentKey, string PlaceKey, string ArrestType,
        TimeSpan Ago, string[] Charges, string? Narrative, bool Close, bool Finalize = false);

    /// <summary>The seeded citation's description, by which the demo's later steps find it (<see cref="DemoNibrsSubmissions"/>).</summary>
    internal static string CitationDescription(string key) => CitationSeeds.Single(s => s.Key == key).Description;

    /// <param name="Statute">Printed in the "Sec." blank beside the State Statute box.</param>
    /// <param name="OfficerKey">Key into <see cref="Officers"/>.</param>
    private sealed record CitationSeed(
        string Key, string PersonKey, string? IncidentKey, string PlaceKey, TimeSpan Ago,
        string Description, string[] Charges, string Statute, string OfficerKey);

    private static TimeSpan Days(double d) => TimeSpan.FromDays(d);
    private static TimeSpan Hours(double h) => TimeSpan.FromHours(h);

    private static readonly PlaceSeed[] Places =
    [
        // Made-up places on made-up streets of downtown Plano (DemoPlaces), at points of its blocks, so no real shop, home or
        // person is tied to a seeded record. Only the two intersections and the court are real public places.
        new("pharmacy",  "2300", "Wrenfield",  "Blvd", "Cottonbell Pharmacy",                      33.0242, -96.6990, PreDirection: "E", OtherName: "Cottonbell on Wrenfield"),
        new("5th-main",  null,   "15th",  "St",   null,                             33.0200, -96.6990, CrossStreet: "K", CrossStreetType: "Ave"),
        new("library",   "1501", "Quillwood",  "St",   "Cedar Elm Library",             33.0215, -96.7008),
        new("oak22",     "1928", "Harrow",     "Ave",  "Pecan Row Senior Living",   33.0228, -96.7040, Apt: "105"),
        new("quickstop", "3601", "Dovetail",  "St",   "Redbud Corner Store",                       33.0199, -96.7115, PreDirection: "E"),
        new("park",      "901",  "Marlow",  "St",   "Lantern Hill Park",                   33.0203, -96.7020, PreDirection: "E"),
        new("mall",      "3513", "Wrenfield",  "Blvd", "Harvest Lane Market",    33.0315, -96.7010, PreDirection: "E", OtherName: "Harvest Lane"),
        new("elm415",    "930",  "Marlow",  "St",   "Marlow Court Apartments",         33.0183, -96.7000, Apt: "312", PreDirection: "E"),
        new("taproom",   "1004", "Marlow",  "St",   "The Brass Finch Pub",               33.0199, -96.7000, PreDirection: "E"),
        new("storage",   "2200", "Harrow",     "Ave",  "Juniper Gate Storage",                 33.0128, -96.6990),
        new("oak-center", null,  "14th",  "St",   null,                             33.0182, -96.7040, CrossStreet: "H", CrossStreetType: "Ave"),
        new("pecan610",  "1200", "Marlow",  "St",   "Alder Flats Apartments",               33.0225, -96.6965, Apt: "214", PreDirection: "E"),
        new("willow1450","1045", "Marlow",  "Pl",   "Quarry Bend Apartments",       33.0212, -96.6945, Apt: "208"),
        new("lakeview88","1200", "Marlow",  "St",   "Alder Flats Apartments",               33.0240, -96.7008, Apt: "327", PreDirection: "E"),
        // Homes for the people the seeded citations are written to: a citation must carry the defendant's address.
        new("junction118", "930", "Marlow", "St",  "Marlow Court Apartments",         33.0183, -96.7000, Apt: "118", PreDirection: "E"),
        new("junction226", "930", "Marlow", "St",  "Marlow Court Apartments",         33.0183, -96.7000, Apt: "226", PreDirection: "E"),
        new("at15th109", "1200", "Marlow",  "St",   "Alder Flats Apartments",               33.0225, -96.6965, Apt: "109", PreDirection: "E"),
        new("at15th412", "1200", "Marlow",  "St",   "Alder Flats Apartments",               33.0225, -96.6965, Apt: "412", PreDirection: "E"),
        new("link301",   "1045", "Marlow",  "Pl",   "Quarry Bend Apartments",       33.0212, -96.6945, Apt: "301"),
        // Where the seeded citations tell defendants to appear.
        new(CourtPlaceKey, "909", "14th", "St",   "Plano Municipal Court",          33.0191, -96.6983, PreDirection: "E"),
    ];

    /// <summary>
    /// Where each place used to be seeded, when the demo was a made-up "Riverbend, TX 78640" whose pins sat in an
    /// empty field south of Austin. Databases seeded before the move still hold these coordinates, and
    /// <see cref="RelocateLegacyPlacesAsync"/> rewrites those locations to the downtown Plano places in <see cref="Places"/>.
    /// </summary>
    private static readonly Dictionary<string, (double Lat, double Lng)> LegacyPlaceCoordinates = new()
    {
        ["pharmacy"]   = (30.0712, -97.9318),
        ["5th-main"]   = (30.0668, -97.9405),
        ["library"]    = (30.0651, -97.9377),
        ["oak22"]      = (30.0623, -97.9442),
        ["quickstop"]  = (30.0701, -97.9520),
        ["park"]       = (30.0589, -97.9351),
        ["mall"]       = (30.0874, -97.9289),
        ["elm415"]     = (30.0640, -97.9468),
        ["taproom"]    = (30.0659, -97.9398),
        ["storage"]    = (30.0782, -97.9611),
        ["oak-center"] = (30.0631, -97.9401),
        ["pecan610"]   = (30.0557, -97.9284),
        ["willow1450"] = (30.0729, -97.9187),
        ["lakeview88"] = (30.0815, -97.9452),
    };

    /// <summary>Formatted address as Google would give it: "600 W 15th St, Plano, TX 75074", or "15th St &amp; K Ave, Plano, TX 75074".</summary>
    private static string FormatAddress(PlaceSeed p)
    {
        var apt = p.Apt is null ? "" : $" #{p.Apt}";
        return $"{p.StreetLine}{apt}, {City}, {StateCode} {Zip}";
    }

    /// <summary>
    /// Rewrites seeded locations that are still at their old Riverbend coordinates to their downtown Plano address
    /// and coordinates. Runs on every start and only touches a location whose point is exactly an old seed
    /// value, so a location someone has re-pinned or edited is left alone. One whose point is still only the text recorded before the
    /// numbers (this runs before <c>LocationCoordinatesBackfill</c>) is told by that text. Goes through the normal lock / update /
    /// release commands, so the change is audited and the read models follow. A location another user has locked
    /// is skipped and retried on the next start.
    /// </summary>
    private static async Task RelocateLegacyPlacesAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, ILogger logger)
    {
        var placeByLegacyPoint = Places
            .Where(p => LegacyPlaceCoordinates.ContainsKey(p.Key))
            .ToDictionary(p => LegacyPlaceCoordinates[p.Key]);
        var latitudes = placeByLegacyPoint.Keys.Select(k => k.Lat).ToList();
        var texts = placeByLegacyPoint.Keys.Select(k => GeoCoordinates.Text(k.Lat, k.Lng)).ToList();
        PlaceSeed? PlaceAt(Location l)
        {
            var point = l is { Latitude: { } lat, Longitude: { } lng } ? (lat, lng)
                : GeoCoordinates.TryReadPoint(l.LegacyCoordinatesText, out var readLat, out var readLng) ? (readLat, readLng) : default;
            return placeByLegacyPoint.GetValueOrDefault(point);
        }

        var stale = (await db.Locations.AsNoTracking()
            .Where(l => l.JurisdictionId == jurisdictionId
                     // Moved as a street address: somebody who made one an intersection has edited it (roadmap 1.12).
                     && l.Kind == LocationKinds.Address
                     && (l.Latitude != null ? latitudes.Contains(l.Latitude.Value) : l.LegacyCoordinatesText != null && texts.Contains(l.LegacyCoordinatesText)))
            .ToListAsync())
            .Where(l => PlaceAt(l) is not null)
            .ToList();
        if (stale.Count == 0)
            return;

        var picklists = sp.GetRequiredService<IPicklistService>();
        async Task<Dictionary<string, Guid>> LoadAsync(string type)
            => (await picklists.GetItemsAsync(type, activeOnly: false))
                .GroupBy(x => x.Value, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        var directions = await LoadAsync(PicklistTypes.Direction);
        var streetTypes = await LoadAsync(PicklistTypes.StreetType);
        Guid? Lookup(Dictionary<string, Guid> ids, string? value)
            => value is not null && ids.TryGetValue(value, out var id) ? id : null;

        var sender = sp.GetRequiredService<ISender>();
        var moved = 0;
        foreach (var l in stale)
        {
            var p = PlaceAt(l)!;
            try
            {
                await sender.Send(new AcquireLocationLockCommand(l.Id));
            }
            catch (Exception ex)
            {
                logger.LogInformation(ex, "Demo dataset: location {RecordNumber} is locked; it will be moved on a later start.", l.RecordNumber);
                continue;
            }

            try
            {
                // Read under the lock, as the page does when its edit begins (1.25: a save names the version it began from).
                var now = await db.Locations.AsNoTracking().Include(x => x.PlaceNames).SingleAsync(x => x.Id == l.Id);
                await sender.Send(new SaveLocationCommand(
                    l.Id,
                    p.Kind,
                    StreetAddress: p.Street,
                    City: City,
                    StreetNumber: p.Number,
                    PreDirectionId: Lookup(directions, p.PreDirection),
                    StreetTypeId: Lookup(streetTypes, p.StreetType),
                    CrossStreetName: p.CrossStreet,
                    CrossStreetTypeId: Lookup(streetTypes, p.CrossStreetType),
                    // It said what the number it was saved with is.
                    UnitType: p.Apt == now.AptSuite ? now.UnitType : null,
                    AptSuite: p.Apt,
                    County: now.County,
                    StateId: now.StateId,
                    CountryId: now.CountryId,
                    Zip: Zip,
                    PlaceDescription: now.PlaceDescription,
                    // What the seed says nothing of stays as it is, its other names included.
                    PlaceNames: [.. new[] { p.PlaceName }.OfType<string>(), .. now.AllPlaceNames.Where(n => n != now.CommonPlaceName && n != p.PlaceName)],
                    PremiseTypeCode: now.PremiseTypeCode,
                    Floors: now.Floors,
                    Comments: now.Comments,
                    Address: FormatAddress(p),
                    ExpectedVersion: now.ContentVersion,
                    Latitude: p.Lat,
                    Longitude: p.Lng,
                    CoordinateSource: CoordinateSources.Geocoder));
                moved++;
            }
            catch (Exception ex)
            {
                // A field the agency has since required, for one: the others are still moved.
                logger.LogWarning(ex, "Demo dataset: could not move location {RecordNumber} to its current coordinates.", l.RecordNumber);
            }
            finally
            {
                await sender.Send(new ReleaseLocationLockCommand(l.Id));
            }
        }

        logger.LogInformation("Demo dataset: moved {Moved} of {Stale} seeded location(s) to downtown Plano.", moved, stale.Count);
    }

    private static readonly PersonSeed[] People =
    [
        new("carter",   "Carter",   "Marcus",  "James",   "M", "B", "N", new(1994, 3, 12),  71, 185, "BLK", "BRO", "41872256", "willow1450", "972-555-0142"),
        new("alvarez",  "Alvarez",  "Sofia",   "Isabel",  "F", "W", "H", new(1988, 7, 22),  64, 135, "BRO", "BRO", "30219874", "pecan610",   "972-555-0178"),
        new("nguyen",   "Nguyen",   "Daniel",  "Minh",    "M", "A", "N", new(1979, 11, 2),  68, 160, "BLK", "BRO", "27736410", "lakeview88", "972-555-0115"),
        new("brooks",   "Brooks",   "Hannah",  "Lee",     "F", "W", "N", new(2001, 5, 30),  66, 140, "BLN", "BLU", "45590123", "elm415",     "972-555-0193"),
        new("hollis",   "Hollis",   "Raymond", "Earl",    "M", "W", "N", new(1967, 1, 18),  70, 210, "GRY", "BLU", null,       null,         null),
        new("whitaker", "Whitaker", "Eleanor", "Mae",     "F", "W", "N", new(1941, 9, 9),   62, 120, "WHI", "HAZ", null,       "oak22",      "972-555-0107"),
        new("reyes",    "Reyes",    "Anthony", "Michael", "M", "W", "H", new(1998, 12, 4),  69, 175, "BLK", "BRO", "48812037", "elm415",     null),
        new("patel",    "Patel",    "Priya",   null,      "F", "A", "N", new(1990, 2, 14),  63, 125, "BLK", "BRO", "39904418", null,         "972-555-0166"),
        new("doyle",    "Doyle",    "Kevin",   "Patrick", "M", "W", "N", new(1985, 6, 27),  73, 230, "RED", "GRN", "33671205", "junction118", "972-555-0121"),
        new("simmons",  "Simmons",  "Tyler",   "Ray",     "M", "B", "N", new(1996, 8, 19),  72, 190, "BLK", "BRO", "46120987", "at15th109", "972-555-0154"),
        new("foster",   "Foster",   "Jessica", "Lynn",    "F", "W", "N", new(2004, 10, 11), 65, 130, "BRO", "GRN", "50017733", "link301", null),
        new("kim",      "Kim",      "Jason",   "Ho",      "M", "A", "N", new(1975, 4, 3),   67, 165, "BLK", "BRO", "25548861", null,         "972-555-0139"),
        new("morales",  "Morales",  "Luis",    "Antonio", "M", "W", "H", new(2003, 1, 25),  68, 155, "BLK", "BRO", null, "junction226", null),
        new("bennett",  "Bennett",  "Chloe",   "Anne",    "F", "W", "N", new(2006, 3, 8),   64, 120, "BLN", "BLU", "52230419", "at15th412", null),
        new("pruett",   "Pruett",   "Walter",  "Dale",    "M", "W", "N", new(1969, 5, 6),   71, 195, "GRY", "BLU", null,       null,         "972-555-0148"),
    ];

    private const string DpsPrefix = "dps:";

    // DPS offense codes (list version 20) used by the seeded incidents and arrests, with the generic
    // charges.tx.json row to fall back on. Class C offenses (disorderly conduct, theft under $100,
    // paraphernalia, the traffic charges) are not itemised in the DPS list and keep the generic rows, which cite
    // their statutes (post-MVP item 8).
    private const string BurglaryOfBuilding = "dps:22990001|Burglary";          // PC 30.02(c)(1), state jail felony
    private const string CriminalTrespass = "dps:57070020|Criminal Trespass";   // PC 30.05(d)(1), Class B
    private const string Robbery = "dps:12990003|Robbery";                      // PC 29.02(b), 2nd degree felony
    private const string EvadingArrest = "dps:48010017|Evading Arrest on Foot"; // PC 38.04(b), Class A
    private const string AssaultBodilyInjury = "dps:13990001|Assault Causing Bodily Injury"; // PC 22.01(a)(1), Class A
    private const string Harassment = "dps:13160012|Harassment";                // PC 42.07(c), Class B
    private const string MarijuanaUnder2Oz = "dps:35620008|Possession of Marijuana < 2 oz"; // HSC 481.121(b)(1), Class B
    private const string GraffitiUnder750 = "dps:29990051|Criminal Mischief Under $100";    // PC 28.08(b)(2), Class B
    private const string Theft750To2500 = "dps:23990193|Larceny-Theft";                     // PC 31.03(e)(3), Class A

    private static readonly IncidentSeed[] IncidentSeeds =
    [
        new("burglary", "26-004512", "CFS-26-018834",
            "Burglary of a business: rear door forced overnight at Cottonbell Pharmacy; register drawer and OTC merchandise taken.",
            "pharmacy", DemoBurglary.OccurredAgo, [BurglaryOfBuilding],
            "On the listed date at approximately 0640 hrs, I (Ofc. J. Ramirez #214) responded to Cottonbell Pharmacy, 2300 E Wrenfield Blvd, regarding a burglary discovered at opening. " +
            "Store manager Sofia Alvarez met me at the front entrance and advised the rear service door had been forced open overnight.\n\n" +
            "I observed pry marks on the door frame consistent with a flat-bladed tool. The cash register drawer (approx. $240) and several boxes of OTC medication were missing. " +
            "Exterior camera footage shows a male in a dark hooded sweatshirt entering at 0247 hrs and leaving at 0258 hrs carrying a black duffel bag.\n\n" +
            "Latent prints were lifted from the register and submitted to the lab. A still from the footage was distributed to patrol. " +
            "Forwarded to investigations for follow-up on the prints.",
            RecordStatus.Open,
            // Found at opening: in at 0247, out at 0258, reported at 0640 (the Records Administrator review's H2).
            Times: new(new TimeOnly(2, 47), new TimeOnly(2, 58), new TimeOnly(6, 40)),
            Persons: [("alvarez", "ReportingParty"), ("carter", "Suspect")]),

        new("collision", "26-004377", "CFS-26-018290",
            "Two-vehicle collision at 15th St & K Ave. Minor damage, no injuries. One driver unable to provide proof of insurance.",
            "5th-main", Days(12) + Hours(7), [],
            "I (Ofc. M. Chen #231) responded to a two-vehicle collision at the intersection of 15th St and K Ave. " +
            "Vehicle 1 (Daniel Nguyen) was northbound on K Ave with a green signal. Vehicle 2 (Hannah Brooks) was turning left from 15th St and failed to yield.\n\n" +
            "Both drivers declined EMS. Damage was limited to V1's front bumper and V2's passenger door. Both vehicles were driven from the scene.\n\n" +
            "Brooks could not provide proof of financial responsibility and was cited (see linked citation). Information was exchanged between the parties.",
            RecordStatus.Closed, Persons: [("nguyen", "Driver"), ("brooks", "Driver")]),

        new("trespass", "26-004421", "CFS-26-018502",
            "Trespass complaint at Cedar Elm Library. Subject identified and issued a criminal trespass warning.",
            "library", Days(9) + Hours(5), [CriminalTrespass],
            "Library staff requested assistance with a male who had been asked to leave at closing and refused. " +
            "I (Ofc. J. Ramirez #214) contacted the subject, identified as Raymond Hollis, in the reading room.\n\n" +
            "Hollis was cooperative once contacted. At the request of the branch manager I issued a written criminal trespass warning for the property, valid for one year, " +
            "and Hollis left without incident. No arrest was made.",
            RecordStatus.Closed, Persons: [("hollis", "Suspect")]),

        new("welfare", "26-004298", "CFS-26-017964",
            "Welfare check on an elderly resident at Pecan Row Senior Living, 1928 Harrow Ave, at the request of family. Resident contacted and well.",
            "oak22", Days(15) + Hours(2), [],
            "Dispatch received a call from the resident's daughter, who had been unable to reach her mother by phone for two days. " +
            "I (Sgt. L. Thompson #108) responded to Pecan Row Senior Living, 1928 Harrow Ave, apartment 105, and made contact with Eleanor Whitaker at her door.\n\n" +
            "Mrs. Whitaker was alert and in good health and explained that her phone had stopped working. I let her use my phone to call her daughter and provided the number for the senior services line. " +
            "She also gave me a ring of keys she had found in the hallway, and an expired canister of pepper spray she wanted destroyed. Both went to the property room. No further action required.",
            RecordStatus.Closed, Persons: [("whitaker", "Involved")]),

        new("robbery", "26-004588", "CFS-26-019127",
            "Robbery at Redbud Corner Store: suspect implied a weapon and demanded cash, fled on foot, and was apprehended nearby.",
            "quickstop", Hours(7), [Robbery, EvadingArrest],
            "Dispatched to a robbery just occurred at Redbud Corner Store, 3601 E Dovetail St. " +
            "Clerk Priya Patel reported that a male approached the counter with his hand in his jacket pocket, said he had a gun, and demanded the money from the register. She complied and handed over approximately $180.\n\n" +
            "The suspect fled westbound on foot. Responding units located a male matching the description two blocks west. He ran when ordered to stop and was detained after a short foot pursuit.\n\n" +
            "No weapon was found. Patel positively identified the suspect, Anthony Reyes, in a field show-up. Cash matching the amount taken was recovered from his jacket. See linked arrest.",
            RecordStatus.Open, Persons: [("patel", "Victim"), ("reyes", "Suspect")]),

        new("taproom", "26-004530", "CFS-26-018911",
            "Disturbance at The Brass Finch Pub: fight between two patrons. One arrested for assault; the other cited for disorderly conduct.",
            "taproom", Days(4) + Hours(1), [AssaultBodilyInjury, "Disorderly Conduct"],
            "Responded with two other units to a fight in progress at The Brass Finch Pub, 1004 E Marlow St. On arrival, staff had separated two male patrons.\n\n" +
            "Witnesses and bar staff stated Kevin Doyle struck Tyler Simmons in the face after an argument at the bar, causing a laceration above his left eye. Simmons declined EMS transport.\n\n" +
            "Doyle was arrested for assault (see linked arrest). After the two were separated, Simmons stood in the parking lot shouting profanities at Doyle and the patrons who had gathered, drawing others toward another fight. " +
            "He was cited for disorderly conduct and released at the scene.",
            RecordStatus.Closed, Persons: [("simmons", "Victim"), ("doyle", "Suspect")]),

        new("shoplift", "26-004571", "CFS-26-019050",
            "Shoplifting at Harvest Lane Market: loss prevention detained a subject with concealed merchandise valued at $64.",
            "mall", Days(1) + Hours(2), ["Theft Under $100"],
            "Loss prevention at Harvest Lane Market, 3513 E Wrenfield Blvd, detained a female who concealed two cosmetics items and a phone case (total retail $64.18) in her purse and walked past the last point of sale.\n\n" +
            "I (Ofc. M. Chen #231) reviewed the store's video, which showed the concealment. The subject, Jessica Foster, admitted taking the items. The merchandise was recovered undamaged.\n\n" +
            "The store requested prosecution. Foster was cited for theft under $100 and issued a trespass warning by store management.",
            RecordStatus.Open, Persons: [("foster", "Suspect")]),

        new("vehicle-theft", "26-004595", "CFS-26-019144",
            "Motor vehicle theft reported at Juniper Gate Storage, 2200 Harrow Ave: 2019 Ford F-150 taken from the gated lot overnight. Report in progress.",
            "storage", Hours(3), ["Motor Vehicle Theft"],
            "Owner Jason Kim reported that his white 2019 Ford F-150 was taken from the fenced lot at Juniper Gate Storage, 2200 Harrow Ave, overnight. The gate keypad log shows no unusual codes. " +
            "The vehicle was entered into NCIC as stolen. Facility video has been requested. (Draft: pending video review.)",
            RecordStatus.Draft, Persons: [("kim", "Victim")]),

        new("harassment", "26-004466", "CFS-26-018677",
            "Harassment complaint: resident at Marlow Court Apartments reports repeated unwanted messages from a former acquaintance.",
            "elm415", Days(7) + Hours(4), [Harassment],
            "The complainant, Hannah Brooks of Marlow Court Apartments, unit 312, reports receiving more than 40 unwanted text messages and calls over the past week from a former acquaintance after asking them to stop.\n\n" +
            "Screenshots were collected and attached to the case file. The complainant was advised of the protective order process. The case has been forwarded to investigations for follow-up.",
            RecordStatus.Open, Persons: [("brooks", "Victim")]),

        new("park", "26-004102", "CFS-26-017201",
            "Narcotics: subject found in possession of marijuana and paraphernalia in Lantern Hill Park after hours.",
            "park", Days(20) + Hours(6), [MarijuanaUnder2Oz, "Possession of Drug Paraphernalia"],
            "While on patrol in Lantern Hill Park after posted closing hours, I (Ofc. J. Ramirez #214) contacted a male seated in a parked vehicle near the pavilion. A strong odor of marijuana was coming from the vehicle.\n\n" +
            "The driver, Tyler Simmons, admitted to having marijuana. A search revealed a plastic bag of a green leafy substance (field weight 0.6 oz) and a glass pipe. " +
            "Simmons was arrested (see linked arrest). The evidence was tagged and submitted to the property room.",
            RecordStatus.Closed, Persons: [("simmons", "Suspect")]),

        // Two thefts with little to go on, so the "To screen" queue has a real choice to sort: a
        // car break-in where only the laptop's serial number is a lead, and a parcel taken from a
        // doorway with nothing at all.
        new("car-break-in", "26-004583", "CFS-26-019088",
            "Theft from a vehicle at Alder Flats Apartments: passenger window broken overnight and a laptop bag taken from the floorboard.",
            "pecan610", Days(2) + Hours(5), [Theft750To2500],
            "The owner, Sofia Alvarez, reported that the front passenger window of her 2017 Honda Civic was broken while it was parked in the resident lot overnight, and a black laptop bag was taken from the floorboard. " +
            "The bag held a Dell Latitude laptop (about $900); the owner provided the serial number from the purchase receipt.\n\n" +
            "No one in the neighboring units heard or saw anything, and the lot has no cameras. No suspect information. The serial number was entered as stolen property.",
            RecordStatus.Open, Persons: [("alvarez", "Victim")]),

        new("porch", "26-004579", "CFS-26-019061",
            "Package theft: a delivered parcel (clothing, about $45) was taken from an apartment doorway at Alder Flats Apartments.",
            "lakeview88", Days(3) + Hours(1), ["Theft Under $100"],
            "The resident, Daniel Nguyen, reported that a parcel the carrier's app showed as delivered at 1:12 PM was gone when he returned at 5:30 PM. The parcel held clothing worth about $45.\n\n" +
            "There are no cameras covering the breezeway and no neighbors were home. No suspect information. The resident was advised to report the loss to the seller.",
            RecordStatus.Open, Persons: [("nguyen", "Victim")]),

        // Two finished reports waiting for supervisor review (roadmap 1.1), so "Awaiting my approval" has work
        // for a visitor to approve or return. Last in the list, so the other seeds keep their record numbers.
        new("graffiti", "26-004590", "CFS-26-019120",
            "Criminal mischief: spray-painted graffiti on the restroom building at Lantern Hill Park, discovered by parks staff.",
            "park", Days(1) + Hours(6), [GraffitiUnder750],
            "Parks maintenance lead Walter Pruett reported fresh spray paint on the north and east walls of the restroom building at Lantern Hill Park, 901 E Marlow St. " +
            "I (Ofc. M. Chen #231) photographed the tags, about 12 sq ft in black and silver paint. Parks estimates cleanup at $350.\n\n" +
            "No witnesses. The tags match two others reported downtown this month; photos were sent to the gang unit for comparison.",
            RecordStatus.Draft, SubmitForReview: true, Persons: [("pruett", "ReportingParty")]),

        new("lost-wallet", "26-004593", "CFS-26-019131",
            "Found property: a wallet with identification turned in at Cedar Elm Library and returned to its owner.",
            "library", Hours(20), [],
            "Library staff turned in a brown leather wallet found in the reading room. It held a Texas driver license, two bank cards and $23 in cash. " +
            "I (Ofc. J. Ramirez #214) contacted the owner, Chloe Bennett, by phone; she collected the wallet at the front desk and confirmed nothing was missing.",
            RecordStatus.Draft, SubmitForReview: true, Persons: [("bennett", "Owner")]),
    ];

    /// <summary>The arrest still being booked, whose tracking number is missing.</summary>
    private const string ArrestWithoutNumbers = "reyes-robbery";

    private static readonly ArrestSeed[] ArrestSeeds =
    [
        new("carter-warrant", "carter", "burglary", "willow1450", "Warrant", DemoBurglary.ArrestedAgo, [BurglaryOfBuilding],
            "The lab matched the latent prints from the pharmacy's register to Marcus Carter, and a magistrate signed a warrant for his arrest. " +
            "Served the warrant at the arrestee's residence, Quarry Bend Apartments, 1045 Marlow Pl #208. Marcus Carter answered the door and was taken into custody without incident. " +
            "A black duffel bag matching the one in the store footage was in plain view in the living room and was seized as evidence.",
            Close: false, Finalize: true),
        new("reyes-robbery", "reyes", "robbery", "quickstop", "OnView", Hours(6), [Robbery, EvadingArrest],
            "Arrestee fled on foot when ordered to stop and was detained after a two-block foot pursuit. He was positively identified by the victim in a field show-up. " +
            "$180 in mixed bills was recovered from his jacket pocket. He was transported to the county jail.",
            Close: false),
        new("doyle-assault", "doyle", "taproom", "taproom", "OnView", Days(4), [AssaultBodilyInjury], null, Close: true),
        new("simmons-park", "simmons", "park", "park", "OnView", Days(20) + Hours(5), [MarijuanaUnder2Oz, "Possession of Drug Paraphernalia"], null, Close: true),
    ];

    private static readonly CitationSeed[] CitationSeeds =
    [
        new("brooks-insurance", "brooks", "collision", "5th-main", Days(12) + Hours(6),
            "No proof of financial responsibility after a collision at 15th St & K Ave.", ["No Insurance (FMFR)"],
            "TRC 601.191", "chen"),
        // Not public intoxication: CCP 14.06(b) does not allow a citation in place of arrest for PC 49.02.
        new("simmons-dc", "simmons", "taproom", "taproom", Days(4),
            "Disorderly conduct: subject shouted profanities at patrons in the parking lot of The Brass Finch Pub after a fight, tending to incite another.", ["Disorderly Conduct"],
            "PC 42.01(a)(1)", "chen"),
        new("foster-theft", "foster", "shoplift", "mall", Days(1) + Hours(1),
            "Theft of merchandise valued at $64.18 from Harvest Lane Market.", ["Theft Under $100"],
            "PC 31.03(e)(1)", "chen"),
        new(StopCitationKey, "morales", null, "oak-center", Days(5) + Hours(9),
            "Traffic stop for a stop sign violation at 14th St & H Ave. Driver unlicensed and uninsured.", ["Ran Stop Sign", "Driving Without License", "No Insurance (FMFR)"],
            "TRC 544.010; TRC 521.021; TRC 601.191", "chen"),
        new("bennett-mip", "bennett", null, "park", Days(10) + Hours(3),
            "Minor in possession of alcohol at Lantern Hill Park after hours.", ["Minor in Possession of Alcohol"],
            "ABC 106.05", "ramirez"),
        new("doyle-container", "doyle", null, "taproom", Days(18) + Hours(2),
            "Open container of alcohol in a vehicle parked on E Marlow St outside The Brass Finch Pub.", ["Open Container"],
            "PC 49.031", "chen"),
    ];

    /// <summary>
    /// A report's review as two people do it: <paramref name="author"/> submits it, and <paramref name="approver"/>, who wrote none of
    /// it, approves what was submitted. When the officers' accounts could not be made both are the demo admin, whose report it then is
    /// and who approves it in one action, as the agency allows.
    /// </summary>
    internal static async Task ApproveAsync(AppDbContext db, Guid incidentId, ISender author, ISender approver)
    {
        if (ReferenceEquals(author, approver))
        {
            await author.Send(new SubmitIncidentForReviewCommand(incidentId, ApproveNow: true));
            return;
        }
        await author.Send(new SubmitIncidentForReviewCommand(incidentId));
        await ApproveSubmittedAsync(db, incidentId, approver);
    }

    /// <summary>The second half of <see cref="ApproveAsync"/>: <paramref name="approver"/> approves the report that waits for review.</summary>
    internal static async Task ApproveSubmittedAsync(AppDbContext db, Guid incidentId, ISender approver)
    {
        var reviewId = await db.Incidents.AsNoTracking().Where(i => i.Id == incidentId)
            .SelectMany(i => i.Reviews).Where(r => r.Outcome == ReviewOutcomes.Pending).Select(r => r.Id).SingleAsync();
        await approver.Send(new ApproveIncidentReportCommand(incidentId, reviewId, Note: null));
    }

    /// <summary>
    /// Moves a report's one review from the start-up time to when it was submitted and approved, with the first opening the approval
    /// made and the authors' last changes, which came before it: a change after the approval is an amendment, and the demo shows none.
    /// </summary>
    internal static async Task StampReviewAsync(AppDbContext db, Guid incidentId, DateTime submitted, DateTime approved)
    {
        await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).SelectMany(i => i.Reviews)
            .ExecuteUpdateAsync(u => u
                .SetProperty(r => r.SubmittedAtUtc, submitted)
                .SetProperty(r => r.DecidedAtUtc, r => r.DecidedAtUtc == null ? null : approved));
        await db.IncidentContributors.IgnoreQueryFilters().Where(c => c.IncidentId == incidentId)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.LastChangedAtUtc, submitted));
        await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId && i.FirstOpenedAtUtc != null)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.FirstOpenedAtUtc, approved));
        await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId && i.ApprovedAtUtc != null)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.ApprovedAtUtc, approved));
        // What its writer was told of it (roadmap 4.4), so an officer's home page is not full of approvals from months ago.
        await db.WorkNotices.IgnoreQueryFilters().Where(n => n.RecordId == incidentId)
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.HappenedAtUtc, approved));
    }

    // ------------------------------------------------------------------
    // Seeding
    // ------------------------------------------------------------------

    private sealed partial class Seeder(IServiceProvider sp, AppDbContext db, ILogger logger)
    {
        private readonly ISender _sender = sp.GetRequiredService<ISender>();
        private readonly IPicklistService _picklists = sp.GetRequiredService<IPicklistService>();
        private readonly DateTime _now = DateTime.UtcNow;
        private readonly Dictionary<string, Dictionary<string, Guid>> _picklistIds = new();
        private Dictionary<string, Guid> _chargeIds = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, Guid> _dpsChargeIds = new(StringComparer.Ordinal);

        public Dictionary<string, Guid> Locations { get; } = new();
        public Dictionary<string, Guid> Names { get; } = new();
        public Dictionary<string, (Guid Id, long RecordNumber)> Incidents { get; } = new();
        public Dictionary<string, Guid> Arrests { get; } = new();
        public Dictionary<string, Guid> Citations { get; } = new();
        public int Failures { get; private set; }
        /// <summary>The demo officers' accounts by key (<see cref="DemoOfficers"/>); empty when none could be made.</summary>
        private IReadOnlyDictionary<string, Guid> _officers = new Dictionary<string, Guid>();

        /// <summary>The scopes signed in as the officers, by key, each made when its officer first writes; ended by <see cref="SignOutAsync"/>.</summary>
        private readonly Dictionary<string, AsyncServiceScope> _signedIn = new(StringComparer.Ordinal);

        /// <summary>How often the officers' sign-ins are renewed, for a run while the app is open to everyone; null for one before that.</summary>
        public TimeSpan? RenewSignIn { get; init; }

        private readonly List<DemoSeederSignIn> _renewed = [];

        // The seeded weeks, then the year of history (DemoDataset.History.cs) after them, so the weeks keep their record numbers.
        private readonly List<PersonSeed> _people = [.. People];
        private readonly List<IncidentSeed> _incidentSeeds = [.. IncidentSeeds];
        private readonly List<ArrestSeed> _arrestSeeds = [.. ArrestSeeds];

        public async Task RunAsync()
        {
            await Step("seed picklists", SeedPicklistsAsync);
            await Step("seed charges", SeedChargesAsync);
            await LoadLookupsAsync();
            await Step("give the demo officers their badges", SeedOfficerBadgesAsync);

            foreach (var place in Places)
                await Step($"location {place.Key}", () => CreateLocationAsync(place));
            foreach (var person in People)
                await Step($"name {person.Key}", () => CreateNameAsync(person));
            foreach (var incident in IncidentSeeds)
                await Step($"incident {incident.Key}", () => CreateIncidentAsync(incident));
            foreach (var arrest in ArrestSeeds)
                await Step($"arrest {arrest.Key}", () => CreateArrestAsync(arrest));
            foreach (var citation in CitationSeeds)
                await Step($"citation {citation.Key}", () => CreateCitationAsync(citation));

            await ApplyLifecycleAsync();
        }

        /// <summary>
        /// After the reports' content is in: approves, closes or submits them (<see cref="ApplyIncidentReviewAsync"/>),
        /// then spreads the timestamps, so the approvals don't stamp every report with the start-up time (issue #99).
        /// </summary>
        public async Task FinishAsync()
        {
            await ApplyIncidentReviewAsync();
            await SignOutAsync();
            await Step("backdate records", BackdateAsync);
            await Step("remove legacy sample records", RemoveLegacySampleRecordsAsync);
        }

        // The year of history is seeded after the host started, so it stops when the host does (DemoDataset.History.cs).
        private CancellationToken _stop;

        /// <summary>Whether the year of history follows: the seeded places and names are then dated before it.</summary>
        public bool WithHistory { get; init; }

        private async Task Step(string what, Func<Task> action)
        {
            if (_stop.IsCancellationRequested)
                return;

            try
            {
                await action();
            }
            catch (Exception ex)
            {
                Failures++;
                logger.LogWarning(ex, "Demo dataset: could not {Step}.", what);
            }
        }

        /// <summary>The sender of the officer of that key, signed in as them; the demo admin's when the account could not be made.</summary>
        private async Task<ISender> SenderOfAsync(string? officerKey)
        {
            if (officerKey is null || !_officers.ContainsKey(officerKey))
                return _sender;
            if (!_signedIn.TryGetValue(officerKey, out var scope))
            {
                _signedIn[officerKey] = scope = await DemoOfficers.SignedInAsync(sp, DemoOfficers.All.Single(o => o.Key == officerKey).Email);
                if (RenewSignIn is { } every)
                    _renewed.Add(await DemoSeederSignIn.KeepAsync(scope.ServiceProvider, logger, every));
            }
            return scope.ServiceProvider.GetRequiredService<ISender>();
        }

        /// <summary>Ends the officers' scopes; again when there are none left does nothing.</summary>
        public async Task SignOutAsync()
        {
            foreach (var signedIn in _renewed)
                await signedIn.DisposeAsync();
            _renewed.Clear();
            foreach (var scope in _signedIn.Values)
                await scope.DisposeAsync();
            _signedIn.Clear();
        }

        // ---- Reference data ----

        private async Task SeedPicklistsAsync()
        {
            // System defaults for every picklist type that has them (arrest types,
            // street types, directions, violation codes, ...).
            var types = typeof(PicklistTypes)
                .GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.IsLiteral && f.FieldType == typeof(string))
                .Select(f => (string)f.GetRawConstantValue()!);
            foreach (var type in types)
                await _sender.Send(new SeedDefaultPicklistItemsCommand(type));

            // Sex, race, hair and eye colour now have NCIC system defaults, seeded above.
            // Suffixes and states, seeded here.
            await EnsurePicklistAsync(PicklistTypes.Suffix, FakeNameData.SuffixDefaults);
            await EnsurePicklistAsync(PicklistTypes.State,
                FakeNameData.States.Select((s, i) => (s.Value, s.Label, i + 1)).ToArray());
            // Courts are agency-defined; citations need one (issue #124).
            await EnsurePicklistAsync(PicklistTypes.Court, [(CourtCode, CourtLabel, 1)]);
            // So are the jails (post-MVP item 5).
            await EnsurePicklistAsync(PicklistTypes.BookingFacility, Jails);
        }

        private async Task EnsurePicklistAsync(string type, (string Value, string Label, int SortOrder)[] defaults)
        {
            var existing = (await _picklists.GetItemsAsync(type, activeOnly: false))
                .Select(x => x.Value)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (value, label, sort) in defaults)
                if (!existing.Contains(value))
                    await _picklists.CreateItemAsync(type, value, label, sort);
        }

        private async Task SeedChargesAsync()
        {
            // DPS rows may already be imported; this seeds the generic agency-defined rows.
            if (await db.Charges.AnyAsync(c => c.DpsListVersion == null)) return;

            var path = ChargeSeedFile.Locate(sp.GetRequiredService<IWebHostEnvironment>(), UsStates.Texas)
                ?? throw new FileNotFoundException($"{ChargeSeedFile.FileName(UsStates.Texas)} seed file not found.");
            await _sender.Send(new SeedChargesCommand(await File.ReadAllTextAsync(path)));
        }

        private async Task LoadLookupsAsync()
        {
            foreach (var type in new[]
                     {
                         PicklistTypes.Sex, PicklistTypes.Race, PicklistTypes.HairColor, PicklistTypes.EyeColor,
                         PicklistTypes.State, PicklistTypes.StreetType, PicklistTypes.Direction,
                         PicklistTypes.Country, PicklistTypes.ArrestType,
                         PicklistTypes.Ethnicity, PicklistTypes.Court, PicklistTypes.ViolationSourceType,
                         PicklistTypes.BookingFacility, PicklistTypes.CustodyReleaseMethod,
                         PicklistTypes.NameInvolvementRole,
                     })
            {
                _picklistIds[type] = (await _picklists.GetItemsAsync(type, activeOnly: false))
                    .GroupBy(x => x.Value, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
            }

            _chargeIds = (await db.Charges.AsNoTracking()
                    .Where(c => c.DpsListVersion == null)
                    .Select(c => new { c.Id, c.OffenseName }).ToListAsync())
                .GroupBy(c => c.OffenseName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);

            _dpsChargeIds = (await db.Charges.AsNoTracking()
                    .Where(c => c.DpsListVersion != null && c.EffectiveTo == null)
                    .Select(c => new { c.Id, c.DpsOffenseCode }).ToListAsync())
                .ToDictionary(c => c.DpsOffenseCode!, c => c.Id, StringComparer.Ordinal);
        }

        private Guid? Pick(string type, string? value)
            => value is not null && _picklistIds.TryGetValue(type, out var ids) && ids.TryGetValue(value, out var id)
                ? id
                : null;

        /// <summary>
        /// Resolves seed charge references: a generic catalog name, or <c>dps:CODE|Fallback name</c> for a
        /// DPS offense code, falling back to the generic row when the DPS list was not imported.
        /// </summary>
        private List<Guid> ChargeIds(IEnumerable<string> names)
        {
            var ids = new List<Guid>();
            foreach (var reference in names)
            {
                var name = reference;
                if (reference.StartsWith(DpsPrefix, StringComparison.Ordinal))
                {
                    var parts = reference[DpsPrefix.Length..].Split('|', 2);
                    if (_dpsChargeIds.TryGetValue(parts[0], out var dpsId))
                    {
                        ids.Add(dpsId);
                        continue;
                    }
                    name = parts.Length > 1 ? parts[1] : parts[0];
                }

                if (_chargeIds.TryGetValue(name, out var id)) ids.Add(id);
                else logger.LogWarning("Demo dataset: charge '{Charge}' not found in the catalog.", reference);
            }
            return ids;
        }

        private DateTime Ago(TimeSpan ago) => _now - ago;

        // Arrest and issue times are entered as agency wall-clock time, the way the record screens enter them, in the
        // demo agency's zone (seeded with the default, Central). Each seed time is an instant, so it is sent as the
        // wall-clock time it shows in that zone with the answer that reads it back as the same instant: on a seed run
        // near the fall-back night a time in the repeated hour would otherwise need the user's choice (#134).
        private static readonly TimeZoneInfo DemoZone = AgencyTimeZone.FromConfigValue(ConfigurationKeys.DefaultTimeZoneId);

        private static readonly string DemoZoneId = AgencyTimeZone.IanaId(DemoZone);

        private AgencyLocalTime AgoAgencyLocal(TimeSpan ago) => AgencyLocalTime.FromUtc(Ago(ago), DemoZone);

        // ---- Records ----

        private async Task CreateLocationAsync(PlaceSeed p)
        {
            var recordNumber = await _sender.Send(new CreateLocationCommand(
                StreetAddress: p.Street,
                City: City,
                StreetNumber: p.Number,
                PreDirectionId: Pick(PicklistTypes.Direction, p.PreDirection),
                StreetTypeId: Pick(PicklistTypes.StreetType, p.StreetType),
                StateId: Pick(PicklistTypes.State, StateCode),
                CountryId: Pick(PicklistTypes.Country, "US"),
                Zip: Zip,
                AptSuite: p.Apt,
                CommonPlaceName: p.PlaceName,
                Address: FormatAddress(p),
                Latitude: p.Lat,
                Longitude: p.Lng,
                CoordinateSource: CoordinateSources.Geocoder,
                PlaceNames: p.OtherName is null ? null : [p.PlaceName!, p.OtherName],
                Kind: p.Kind,
                CrossStreetName: p.CrossStreet,
                CrossStreetTypeId: Pick(PicklistTypes.StreetType, p.CrossStreetType)));

            Locations[p.Key] = await db.Locations.AsNoTracking()
                .Where(l => l.RecordNumber == recordNumber).Select(l => l.Id).SingleAsync();
        }

        private async Task CreateNameAsync(PersonSeed p)
        {
            var dlState = p.Dl is null ? null : Pick(PicklistTypes.State, StateCode);
            var recordNumber = (await _sender.Send(new CreateNameCommand(
                NameType: NameTypes.Person,
                LastOrBusinessName: p.Last,
                FirstName: p.First,
                MiddleName: p.Middle,
                SexId: Pick(PicklistTypes.Sex, p.Sex),
                RaceId: Pick(PicklistTypes.Race, p.Race),
                DateOfBirth: p.Dob,
                DriversLicenseNumber: p.Dl,
                DriversLicenseStateId: dlState,
                HeightInches: p.Height,
                WeightLbs: p.Weight,
                HairColorId: Pick(PicklistTypes.HairColor, p.Hair),
                EyeColorId: Pick(PicklistTypes.EyeColor, p.Eyes),
                SuffixId: null,
                PlaceOfBirth: null,
                FbiNumber: null,
                LocalNumber: null,
                SocialSecurityNumber: null,
                IsCitizen: true,
                DeceasedDate: null,
                PrimaryPhone: p.Phone,
                EthnicityId: Pick(PicklistTypes.Ethnicity, p.Ethnicity)))).RecordNumber;

            var nameId = await db.Names.AsNoTracking()
                .Where(n => n.RecordNumber == recordNumber).Select(n => n.Id).SingleAsync();
            Names[p.Key] = nameId;

            // Home address: names are lockable, so take and release the lock the
            // same way the edit page does.
            if (p.HomeKey is not null && Locations.TryGetValue(p.HomeKey, out var homeId))
            {
                await _sender.Send(new AcquireNameLockCommand(nameId));
                try
                {
                    var version = await db.Names.AsNoTracking()
                        .Where(n => n.Id == nameId).Select(n => n.ContentVersion).SingleAsync();
                    await _sender.Send(new UpdateNameDetailsCommand(
                        nameId, NameTypes.Person, p.Last, p.First, p.Middle,
                        Pick(PicklistTypes.Sex, p.Sex), Pick(PicklistTypes.Race, p.Race), p.Dob,
                        p.Dl, dlState, p.Height, p.Weight,
                        Pick(PicklistTypes.HairColor, p.Hair), Pick(PicklistTypes.EyeColor, p.Eyes),
                        SuffixId: null, PlaceOfBirth: null, FbiNumber: null, LocalNumber: null,
                        SocialSecurityNumber: null, IsCitizen: true, DeceasedDate: null,
                        PrimaryLocationId: homeId, PrimaryPhone: p.Phone,
                        EthnicityId: Pick(PicklistTypes.Ethnicity, p.Ethnicity),
                        ExpectedVersion: version));
                }
                finally
                {
                    await _sender.Send(new ReleaseNameLockCommand(nameId));
                }
            }
        }

        private async Task CreateIncidentAsync(IncidentSeed s)
        {
            var details = new IncidentDetails
            {
                IncidentNum = s.Num,
                // The agency's own local number is optional and is not the CAD call number, so the seed leaves it
                // blank rather than repeating CFSNum (#135).
                LocalNum = string.Empty,
                Description = s.Summary,
                CFSNum = s.Cfs,
            };

            var when = WhenOf(s);
            // Written by its reporting officer, as the narrative tells it, who then submits it (ApplyIncidentReviewAsync).
            var sender = await SenderOfAsync(DemoOfficers.ForIncidents.GetValueOrDefault(s.Key).Reporting);
            var recordNumber = await sender.Send(new CreateIncidentCommand(details, when.Reported));
            var created = await db.Incidents.AsNoTracking()
                .Where(i => i.RecordNumber == recordNumber).Select(i => new { i.Id, i.ContentVersion }).SingleAsync();
            var id = created.Id;
            Incidents[s.Key] = (id, recordNumber);

            // Drafts can be edited without a lock.
            await sender.Send(new SaveIncidentPageCommand(
                id, details,
                LocationId: Locations[s.PlaceKey],
                OccurredOn: when.From,
                ChargeIdsToAdd: ChargeIds(s.Charges),
                ExpectedVersion: created.ContentVersion,
                When: new IncidentWhen(when.To, when.Reported)));

            await sender.Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, id, "Initial report", s.Narrative,
                KindId: await DemoNarrativeKinds.ForAsync(db, NarrativeOwnerTypes.Incident, id)));
            await Step($"name the officers of incident {s.Key}", () => NameIncidentOfficersAsync(sender, s, id, details));
            foreach (var (person, role) in s.Persons ?? [])
                await Step($"name {person} on incident {s.Key}", () => sender.Send(new LinkNameInvolvementCommand(
                    InvolvementOwnerTypes.Incident, id, Names[person],
                    Pick(PicklistTypes.NameInvolvementRole, role) ?? throw new InvalidOperationException($"The agency has no {role} role."))));
        }

        /// <summary>
        /// The demo officers' accounts, and their badges in the agency, so the reports name them with the number they
        /// carry (post-MVP item 1, PR 2). Before the reports, which copy the badge when they name an officer.
        /// </summary>
        private async Task SeedOfficerBadgesAsync()
        {
            _officers = await DemoOfficers.FindAsync(sp.GetRequiredService<UserManager<ApplicationUser>>());
            foreach (var officer in DemoOfficers.All.Where(o => _officers.ContainsKey(o.Key)))
                await _sender.Send(new SetBadgeNumberCommand(_officers[officer.Key], officer.Badge));
        }

        /// <summary>
        /// Names the report's reporting and assisting officers, as its narrative tells it, in a save of its own: the first
        /// save moved the report's date, and naming another user the reporting officer waits for a save that keeps it.
        /// </summary>
        private async Task NameIncidentOfficersAsync(ISender sender, IncidentSeed s, Guid id, IncidentDetails details)
        {
            if (!DemoOfficers.ForIncidents.TryGetValue(s.Key, out var named))
                return;
            var officers = DemoOfficers.Choices(_officers,
                [(OfficerOfRecordRoles.Reporting, named.Reporting), .. named.Assisting.Select(a => (OfficerOfRecordRoles.Assisting, (string?)a))]);
            if (officers is null)
                return;
            var version = await db.Incidents.AsNoTracking().Where(i => i.Id == id).Select(i => i.ContentVersion).SingleAsync();
            await sender.Send(new SaveIncidentPageCommand(
                id, details,
                LocationId: Locations[s.PlaceKey],
                OccurredOn: WhenOf(s).From,
                ExpectedVersion: version,
                Officers: officers));
        }

        /// <summary>
        /// When a seeded incident occurred and was reported (post-MVP item 2), as UTC instants: its <see cref="IncidentSeed.Times"/>
        /// on the date its <see cref="IncidentSeed.Ago"/> falls on in the demo agency's zone, or that instant and twenty
        /// minutes later.
        /// </summary>
        private (DateTime From, DateTime? To, DateTime Reported) WhenOf(IncidentSeed s)
        {
            var at = Ago(s.Ago);
            if (s.Times is not { } times)
                return (at, null, at + TimeSpan.FromMinutes(20));
            var day = AgencyLocalTime.FromUtc(at, DemoZone).Local.Date;
            DateTime Utc(TimeOnly time) => AgencyLocalTime.FromLocal(day + time.ToTimeSpan(), DemoZone).Utc;
            return (Utc(times.From), times.To is { } to ? Utc(to) : null, Utc(times.Reported));
        }

        private async Task CreateArrestAsync(ArrestSeed s)
        {
            var incident = Incidents[s.IncidentKey];
            var nameId = Names[s.PersonKey];
            var locationId = Locations[s.PlaceKey];
            var arrestTime = AgoAgencyLocal(s.Ago);
            var arrestedAt = arrestTime.Local;
            var sender = await SenderOfAsync(DemoOfficers.ForArrests.GetValueOrDefault(s.Key).Arresting);

            var recordNumber = await sender.Send(new CreateArrestCommand(
                NameId: nameId,
                ArrestedAt: arrestedAt,
                IncidentRecordNumbers: [incident.RecordNumber],
                PrimaryIncidentId: incident.Id,
                LocationId: locationId,
                EntryTimeZoneId: DemoZoneId,
                ArrestedAtChoice: arrestTime.ChoiceIn(DemoZone)));

            var arrest = await db.Arrests.AsNoTracking()
                .Where(a => a.RecordNumber == recordNumber)
                .Select(a => new { a.Id, a.ArrestNum, a.ContentVersion })
                .SingleAsync();
            Arrests[s.Key] = arrest.Id;

            await sender.Send(new SaveArrestPageCommand(
                arrest.Id, nameId, arrestedAt,
                ArrestTypeId: Pick(PicklistTypes.ArrestType, s.ArrestType),
                ArrestNum: arrest.ArrestNum ?? string.Empty,
                LocationId: locationId,
                PrimaryIncidentId: incident.Id,
                ChargeIdsToAdd: ChargeIds(s.Charges),
                ExpectedVersion: arrest.ContentVersion));

            if (s.Narrative is not null)
                await sender.Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Arrest narrative", s.Narrative,
                    KindId: await DemoNarrativeKinds.ForAsync(db, NarrativeOwnerTypes.Arrest, arrest.Id)));

            var custody = CustodySeeds.GetValueOrDefault(s.Key) ?? HistoryCustody(s.ArrestType, recordNumber);
            if (s.Key != ArrestWithoutNumbers)
                await Step($"record the numbers of arrest {s.Key}",
                    () => RecordArrestNumbersAsync(sender, arrest.Id, recordNumber, nameId, arrestedAt, booked: custody.Booked is not null));
            await Step($"record the custody of arrest {s.Key}", () => RecordCustodyAsync(sender, arrest.Id, custody, s.Ago));

            // The arresting and transporting officers, in a save that changes nothing else (as on the incident above).
            if (DemoOfficers.ForArrests.TryGetValue(s.Key, out var named)
                && DemoOfficers.Choices(_officers,
                    (OfficerOfRecordRoles.Arresting, named.Arresting), (OfficerOfRecordRoles.Transporting, named.Transporting)) is { } officers)
                await Step($"name the officers of arrest {s.Key}", async () =>
                {
                    var version = await db.Arrests.AsNoTracking().Where(a => a.Id == arrest.Id).Select(a => a.ContentVersion).SingleAsync();
                    await sender.Send(new SaveArrestPageCommand(
                        arrest.Id, nameId, arrestedAt,
                        ArrestTypeId: Pick(PicklistTypes.ArrestType, s.ArrestType),
                        ArrestNum: arrest.ArrestNum ?? string.Empty,
                        LocationId: locationId,
                        PrimaryIncidentId: incident.Id,
                        ExpectedVersion: version,
                        Officers: officers));
                });
            // Last: it names the arresting officer, the charges and the place as they now are.
            if (s.Key == SwornAffidavitArrest)
                await Step($"write the affidavit of arrest {s.Key}", () => SwearAffidavitAsync(sender, arrest.Id));
        }

        /// <summary>
        /// The numbers the jail and the Livescan station give an arrest (post-MVP item 5), made up in the forms Texas DPS uses: a
        /// booking number, a TRN with its check digit, the person's SID (the same on each of their arrests) and a TRS for each
        /// charge. A person no jail took has no booking number. The newest arrest is left without any, so the demo shows one whose
        /// tracking number is missing.
        /// </summary>
        private async Task RecordArrestNumbersAsync(ISender sender, Guid arrestId, long recordNumber, Guid nameId, DateTime arrestedAt, bool booked)
        {
            // From the record numbers, so no two arrests, or people, have the same: the demo's year of history is seeded apart.
            var person = await db.Names.AsNoTracking().Where(n => n.Id == nameId).Select(n => n.RecordNumber).SingleAsync();
            var lines = await db.ArrestChargeLinks.AsNoTracking().Where(l => l.ArrestId == arrestId)
                .OrderBy(l => l.Sequence).Select(l => l.Id).ToListAsync();
            await sender.Send(new SaveArrestTrackingCommand(
                arrestId, ExpectedVersion: null,
                BookingNumber: booked ? $"{arrestedAt:yy}-{recordNumber:00000}" : null,
                StateTrackingNumber: TrackingNumber(900_000_000 + recordNumber),
                StateIdNumber: $"{90_000_000 + person}",
                lines.Select((id, i) => new ArrestChargeNumbersInput(id, [$"A{i + 1:000}"])).ToList()));
        }

        /// <summary>Nine digits and the check digit that makes a TRN of them (<see cref="ArrestTrackingRules.Texas"/>).</summary>
        private static string TrackingNumber(long nineDigits)
        {
            var digits = $"{nineDigits:000000000}";
            var check = (11 - digits.Select((c, i) => (c - '0') * (10 - i)).Sum() % 11) % 11;
            return digits + (check == 10 ? "X" : check.ToString(CultureInfo.InvariantCulture));
        }

        private async Task CreateCitationAsync(CitationSeed s)
        {
            var issueTime = AgoAgencyLocal(s.Ago);
            var issuedAt = issueTime.Local;
            var incidentNumbers = s.IncidentKey is null ? new List<long>() : [Incidents[s.IncidentKey].RecordNumber];
            var sender = await SenderOfAsync(s.OfficerKey);

            var recordNumber = await sender.Send(new CreateCitationCommand(
                s.Description, issuedAt, incidentNumbers,
                EntryTimeZoneId: DemoZoneId,
                IssueDateChoice: issueTime.ChoiceIn(DemoZone)));
            var citation = await db.Citations.AsNoTracking()
                .Where(c => c.RecordNumber == recordNumber)
                .Select(c => new { c.Id, c.CitationNum, c.ContentVersion })
                .SingleAsync();
            Citations[s.Key] = citation.Id;

            // Everything a citation must carry before it is issued (issue #124): the defendant's
            // snapshot (with the home address) comes from the linked name.
            await sender.Send(new SaveCitationPageCommand(
                citation.Id,
                DefendantNameId: Names[s.PersonKey],
                Description: s.Description,
                IssueDate: issuedAt,
                CourtId: Pick(PicklistTypes.Court, CourtCode),
                CitationNum: citation.CitationNum ?? string.Empty,
                LocationId: Locations[s.PlaceKey],
                OfficerProfile: OfficerInput(s),
                OffenseDetails: CompleteOffenseDetails(
                    null, s, issuedAt,
                    Pick(PicklistTypes.ViolationSourceType, StateStatuteCode),
                    Locations.TryGetValue(CourtPlaceKey, out var court) ? court : null),
                ChargeIdsToAdd: ChargeIds(s.Charges),
                ExpectedVersion: citation.ContentVersion,
                // One of the seeded citations was written on a stop, whose stop data DemoFieldContacts records.
                FromMotorVehicleStop: s.Key == StopCitationKey));

            // Issuing needs the citation's lock, as on the page, where Issue is offered only in Modify.
            await sender.Send(new AcquireCitationLockCommand(citation.Id));
            try
            {
                await sender.Send(new IssueCitationCommand(citation.Id));
            }
            finally
            {
                await sender.Send(new ReleaseCitationLockCommand(citation.Id));
            }
        }

        // ---- Statuses ----

        private async Task ApplyLifecycleAsync()
        {
            foreach (var s in _arrestSeeds.Where(a => Arrests.ContainsKey(a.Key)))
            {
                var id = Arrests[s.Key];
                var sender = await SenderOfAsync(DemoOfficers.Thompson.Key);
                await Step($"open arrest {s.Key}", () => sender.Send(new OpenArrestCommand(id)));
                if (s.Close || s.Finalize)
                    await Step($"finalize arrest {s.Key}", () => sender.Send(new FinalizeArrestCommand(id)));
                if (s.Close)
                    await Step($"close arrest {s.Key}", () => sender.Send(new CloseArrestCommand(id)));
            }
        }

        /// <summary>
        /// The demo agency reviews incident reports (roadmap 1.1), so a seeded report is opened by its reporting officer submitting it
        /// and a supervisor who did not write it approving it (<see cref="DemoOfficers.ApproverOf"/>); two drafts wait for a visitor's review. Run once the reports'
        /// content is in (the NIBRS segments and property), since an approved report changes only in an amendment.
        /// </summary>
        private async Task ApplyIncidentReviewAsync()
        {
            foreach (var s in _incidentSeeds.Where(i => Incidents.ContainsKey(i.Key) && i.Status != RecordStatus.Draft))
            {
                var id = Incidents[s.Key].Id;
                var approver = await SenderOfAsync(DemoOfficers.ApproverOf(s.Key).Key);
                await Step($"approve incident {s.Key}", async () => await ApproveAsync(
                    db, id, await SenderOfAsync(DemoOfficers.ForIncidents.GetValueOrDefault(s.Key).Reporting), approver));
                if (s.Status == RecordStatus.Closed)
                    await Step($"close incident {s.Key}", () => approver.Send(new CloseIncidentCommand(id)));
            }

            foreach (var s in _incidentSeeds.Where(i => Incidents.ContainsKey(i.Key) && i.SubmitForReview))
            {
                var id = Incidents[s.Key].Id;
                var author = await SenderOfAsync(DemoOfficers.ForIncidents.GetValueOrDefault(s.Key).Reporting);
                await Step($"submit incident {s.Key}", () => author.Send(new SubmitIncidentForReviewCommand(id)));
            }
        }

        // ---- Timestamps (issue #99) ----

        /// <summary>
        /// Every record was stamped with the startup time, so the dashboard feed showed 20 identical
        /// "Created" timestamps. Spread creation over the weeks the dataset describes: places and people first,
        /// each report shortly after the event it describes, and later edits for records that were opened,
        /// closed or followed up. Aggregates are updated (the read-model rebuild repopulates projections from
        /// them), then the projections are rebuilt so both paths agree.
        /// </summary>
        private async Task BackdateAsync()
        {
            var places = Places.Where(p => Locations.ContainsKey(p.Key)).ToList();
            for (var i = 0; i < places.Count; i++)
            {
                // With the year of history on, before the history (DemoHistory), whose reports are at these places.
                var created = _now - Days(WithHistory ? DemoHistory.OldestDaysAgo + 15 : 60) + Hours(9 * i);
                await Stamp(db.Locations, Locations[places[i].Key], created, modified: null);
            }

            await BackdateRecordsAsync(_now - Days(WithHistory ? DemoHistory.OldestDaysAgo + 5 : 45));

            // The rebuild doesn't cover locations and narratives: align their projections directly.
            foreach (var id in Locations.Values)
            {
                var created = await db.Locations.IgnoreQueryFilters().Where(l => l.Id == id).Select(l => l.CreatedAt).SingleAsync();
                await db.LocationReadModels.IgnoreQueryFilters().Where(r => r.Id == id)
                    .ExecuteUpdateAsync(u => u.SetProperty(r => r.CreatedAtUtc, created).SetProperty(r => r.UpdatedAtUtc, created));
            }
        }

        /// <summary>
        /// The names, incidents, arrests and citations this seeder made, stamped at the times their stories give, then the
        /// read models rebuilt from them. <paramref name="firstNameAt"/> is when the first name was written; the others follow
        /// thirteen hours apart.
        /// </summary>
        private async Task BackdateRecordsAsync(DateTime firstNameAt)
        {
            var people = _people.Where(p => Names.ContainsKey(p.Key)).ToList();
            for (var i = 0; i < people.Count; i++)
            {
                var created = firstNameAt + Hours(13 * i);
                await Stamp(db.Names, Names[people[i].Key], created, modified: created.AddMinutes(20));
            }

            foreach (var s in _incidentSeeds.Where(s => Incidents.ContainsKey(s.Key)))
            {
                // Half an hour after it was reported (post-MVP item 2): for most, fifty minutes after it occurred.
                var created = WhenOf(s).Reported + TimeSpan.FromMinutes(30);
                DateTime? modified = s.Status switch
                {
                    RecordStatus.Closed => Earliest(created + Days(2) + Hours(3)),
                    RecordStatus.Open => Earliest(created + Hours(2)),
                    _ => null,
                };
                var id = Incidents[s.Key].Id;
                await Stamp(db.Incidents, id, created, modified);
                // The approval opened the report at the start-up time; the reports' approved date (roadmap 1.21, D3)
                // reads it, so it moves with the report, before its later edits.
                await StampReviewAsync(db, id, Earliest(created + TimeSpan.FromMinutes(35)), Earliest(created + Hours(1)));
                await StampNarratives(NarrativeOwnerTypes.Incident, id, created + TimeSpan.FromMinutes(10));
            }

            foreach (var s in _arrestSeeds.Where(s => Arrests.ContainsKey(s.Key)))
            {
                var created = Ago(s.Ago) + TimeSpan.FromMinutes(35);
                var modified = Earliest(s.Close ? created + Days(1) + Hours(4) : created + Hours(1));
                await Stamp(db.Arrests, Arrests[s.Key], created, modified);
                await StampNarratives(NarrativeOwnerTypes.Arrest, Arrests[s.Key], created + TimeSpan.FromMinutes(15));
            }

            foreach (var s in CitationSeeds.Where(s => Citations.ContainsKey(s.Key)))
            {
                var created = Ago(s.Ago) + TimeSpan.FromMinutes(12);
                await Stamp(db.Citations, Citations[s.Key], created, Earliest(created + TimeSpan.FromMinutes(6)));
            }

            await _sender.Send(new RebuildReadModelsCommand());
        }

        /// <summary>Never stamp a time in the future (records created minutes ago keep "now").</summary>
        private DateTime Earliest(DateTime value) => value < _now ? value : _now;

        private static Task<int> Stamp<T>(DbSet<T> set, Guid id, DateTime created, DateTime? modified)
            where T : Modules.Records.Domain.Common.Primitives.AggregateRoot
            => set.IgnoreQueryFilters()
                .Where(e => e.Id == id)
                .ExecuteUpdateAsync(u => u
                    .SetProperty(e => e.CreatedAt, created)
                    .SetProperty(e => e.ModifiedAt, modified));

        private async Task StampNarratives(string ownerType, Guid ownerId, DateTime when)
        {
            var narrativeIds = await db.NarrativeLinks.IgnoreQueryFilters()
                .Where(l => l.OwnerType == ownerType && l.OwnerId == ownerId)
                .Select(l => l.NarrativeId)
                .ToListAsync();
            foreach (var id in narrativeIds)
            {
                await Stamp(db.Narratives, id, when, modified: null);
                await db.NarrativeReadModels.IgnoreQueryFilters().Where(r => r.Id == id)
                    .ExecuteUpdateAsync(u => u.SetProperty(r => r.CreatedAtUtc, when).SetProperty(r => r.UpdatedAtUtc, when));
            }
        }

        /// <summary>
        /// Older builds seeded a handful of bare placeholder records (no people,
        /// places or charges). Soft-delete them so the demo shows only this dataset.
        /// </summary>
        private async Task RemoveLegacySampleRecordsAsync()
        {
            var incidents = await db.Incidents.AsNoTracking()
                .Where(i => LegacyIncidentNums.Contains(i.IncidentNum)).Select(i => i.Id).ToListAsync();
            foreach (var id in incidents)
                await _sender.Send(new SoftDeleteIncidentCommand(id));

            var arrests = await db.Arrests.AsNoTracking()
                .Where(a => LegacyArrestNums.Contains(a.ArrestNum)).Select(a => a.Id).ToListAsync();
            foreach (var id in arrests)
                await _sender.Send(new SoftDeleteArrestCommand(id));

            var citations = await db.Citations.AsNoTracking()
                .Where(c => LegacyCitationNums.Contains(c.CitationNum)).Select(c => c.Id).ToListAsync();
            foreach (var id in citations)
                await _sender.Send(new SoftDeleteCitationCommand(id));
        }
    }
}

/// <summary>Finds the Texas DPS files shipped with the app (see Documents/dps/README.md).</summary>
internal static class DpsOffenseCodeSeedFile
{
    public const string FileName = "v20offensecodes.xls";
    public const string NibrsMappingFileName = "txucroffensecodetable.xlsx";

    public static string? Locate(IWebHostEnvironment env, string fileName)
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "SeedData", "dps", fileName),
            Path.GetFullPath(Path.Combine(env.ContentRootPath, "..", "Documents", "dps", fileName)),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }
}

/// <summary>
/// Finds the charge catalog seed file shipped with the app for a state, <c>charges.{state}.json</c>
/// (today only <c>charges.tx.json</c>; see <c>StateProfile.HasChargeSeed</c>). Null when there is no seed
/// for that state.
/// <para>
/// <c>SeedChargesHandler</c> refuses another state's seed and stamps each row with the seed's state
/// (<c>Charge.State</c>). An agency seeded while it was Texas (the default when <c>AgencyState</c> is unset)
/// that later changes its state keeps those rows for the records linked to them, but pickers no longer offer
/// them and the link handlers refuse them; the Charges screen flags them for an administrator to review.
/// </para>
/// </summary>
internal static class ChargeSeedFile
{
    public static string FileName(string stateCode) => $"charges.{stateCode.Trim().ToLowerInvariant()}.json";

    public static string? Locate(IWebHostEnvironment env, string stateCode)
    {
        if (string.IsNullOrWhiteSpace(stateCode))
            return null;

        var fileName = FileName(stateCode);
        string[] candidates =
        [
            // Published / Docker: copied next to the app (see the UI .csproj).
            Path.Combine(AppContext.BaseDirectory, "SeedData", fileName),
            // Running from the source tree.
            Path.GetFullPath(Path.Combine(env.ContentRootPath, "..", "Documents", fileName)),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }
}

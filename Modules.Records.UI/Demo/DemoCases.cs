using MediatR;
using Modules.Records.Application.Organization.Commands;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Cases.Commands.ApproveCaseClosure;
using Modules.Records.Application.Cases.Commands.ChangeCaseStatus;
using Modules.Records.Application.Cases.Commands.CloseCase;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Commands.ScreenInCase;
using Modules.Records.Application.Cases.Commands.ScreenOutCase;
using Modules.Records.Application.Cases.Commands.SuspendCase;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Case management for the demo agency: two investigators (accounts with no password, so they
/// can be assigned but never signed in to) and a case on every opened incident, with a scripted
/// story for the seeded ones so the queues, caseload and history have something to show.
/// Runs on every start and is idempotent: it opens missing cases, and it only scripts a seeded
/// case that is still untouched (unassigned, with nothing but its opening in the history).
/// </summary>
internal static class DemoCases
{
    internal sealed record Investigator(string Email, string FirstName, string LastName);

    internal static readonly Investigator PropertyDetective = new("investigator.whitfield@demo.authorityrecords.dev", "Dana", "Whitfield");
    internal static readonly Investigator PersonsDetective  = new("investigator.okafor@demo.authorityrecords.dev", "Samuel", "Okafor");

    private enum Who { Property, Persons }

    /// <summary>
    /// The story's suspension or closure goes through the approval workflow: the investigator asks,
    /// and a supervisor approves it (<see cref="Approved"/>) or it is left for the visitor (<see cref="Waiting"/>).
    /// </summary>
    private enum Ask { Approved, Waiting }

    /// <param name="Gap">From the case's opening to its assignment; left out, the steps are spread a day or so apart.</param>
    /// <param name="StatusDaysAgo">When the case got its last status; left out, a step after the assignment.</param>
    private sealed record Story(
        string IncidentNum,
        Who? AssignTo,
        string? UnitValue,
        string? AssignNote,
        CaseStatus? Status,
        string? StatusNote,
        string? SuspendCode,
        string? CloseCode,
        string? Explanation,
        Work[]? Activities = null,
        Chore[]? Tasks = null,
        string[]? Factors = null,
        string? ScreenOutCode = null,
        string? VictimNotifiedBy = null,
        Ask? Asked = null,
        string? ApprovalNote = null,
        TimeSpan? Gap = null,
        double? StatusDaysAgo = null);

    /// <summary>
    /// An activity-log entry, done by the case's investigator. <paramref name="At"/> places it
    /// between the assignment (0) and now, or the suspension for a suspended case (1); <paramref name="FromArrest"/> gives the time instead, from the arrest's.
    /// </summary>
    /// <param name="Task">When set, the work was first assigned as a task with these instructions, and this entry completed it.</param>
    private sealed record Work(string Type, double At, string Summary, string? Task = null, Func<DateTime, DateTime>? FromArrest = null);

    /// <summary>
    /// An open task on the case, assigned <paramref name="AssignedDaysAgo"/> days ago by the case's
    /// investigator and due <paramref name="DueInDays"/> from today (negative is overdue). It is for
    /// the investigator unless <paramref name="For"/> names the other one.
    /// </summary>
    private sealed record Chore(string Type, string Instructions, int DueInDays, int AssignedDaysAgo, Who? For = null);

    /// <summary>
    /// What happened to each seeded incident's case. The shoplift, the car break-in and the parcel
    /// theft are left in the "To screen" queue on purpose, with the reporting officer's solvability
    /// answers, so a visiting supervisor has a real screening decision to make; the harassment
    /// case goes quiet after one call, so the "No recent activity" queue has something to show.
    /// Cases given to a detective were screened in; the collision and the welfare check were
    /// screened out at intake. The library trespass was suspended at the detective's request with a
    /// sergeant's approval; the assault's closure request is left in "Awaiting approval" for the
    /// visitor to approve or return.
    /// </summary>
    private static readonly Story[] Stories =
    [
        new("26-004512", Who.Property, "PropertyCrimes", "Pry-tool burglaries are on the property crimes rotation.",
            CaseStatus.PendingProsecution, "Carter arrested on the warrant; case filed with the DA for a charging decision.",
            null, null, null,
            [
                new("VictimContact", 0.05, "Met the store manager and confirmed the loss: register drawer (about $240) and several boxes of OTC medication."),
                new("VideoReview", 0.2, "Reviewed the full exterior footage: one male, dark hooded sweatshirt, in at 02:47 and out at 02:58 with a black duffel bag. No vehicle in frame."),
                new("LabSubmission", 0.4, "Lab result on the register latents: match to Marcus Carter.",
                    Task: "Follow up with the lab on the latents lifted from the register.", FromArrest: DemoBurglary.LabMatchUtc),
                new("ArrestWarrant", 0.5, "Arrest warrant for Carter signed by the magistrate.", FromArrest: DemoBurglary.WarrantSignedUtc),
                new("ProsecutorConference", 0.9, "Walked the ADA through the prints and the video; charging decision expected next week."),
            ],
            [
                new("VictimContact", "Get the store's written loss statement and a restitution figure for the ADA.", 5, 1),
                new("PawnCheck", "Run Marcus Carter through the pawn database for the OTC medication and anything else from the store.", 1, 2, Who.Persons),
            ],
            Factors: [SolvabilityFactors.SuspectDescribed, SolvabilityFactors.ModusOperandi, SolvabilityFactors.PhysicalEvidence],
            // Assigned the day it was reported and pending since the filing (FilingStories), so the prints, the warrant and the arrest fall between.
            Gap: TimeSpan.FromHours(4), StatusDaysAgo: 0.4),
        new("26-004588", Who.Persons, "CrimesAgainstPersons", "Robbery with an arrest near the scene; follow-up for the filing packet.",
            CaseStatus.PendingLab, "Store video sent to the lab for comparison with the booking photo.",
            null, null, null,
            [
                new("WitnessInterview", 0.2, "Recorded statement from the clerk: the suspect said he had a gun, but she never saw one."),
                new("VideoReview", 0.45, "Pulled the store video; the suspect's face is clear at the counter.",
                    Task: "Pull the store video before the system overwrites it."),
                new("LabSubmission", 0.7, "Sent the video to the lab for a still-image comparison with the booking photo."),
            ],
            [
                new("LabSubmission", "Call the lab for the still-image comparison result; the ADA wants it before filing.", 3, 2),
            ],
            Factors: [SolvabilityFactors.WitnessExists, SolvabilityFactors.SuspectNamed, SolvabilityFactors.SuspectLocated,
                      SolvabilityFactors.SuspectIdentifiable, SolvabilityFactors.PhysicalEvidence]),
        new("26-004421", Who.Property, "PropertyCrimes", null,
            null, null,
            CaseDispositions.VictimUncooperative,
            null,
            "The branch manager wants the trespass warning only and will not support charges. Suspended; to be reopened if Hollis returns to the property.",
            Asked: Ask.Approved,
            ApprovalNote: "Agreed. Send the branch manager a letter confirming the suspension.",
            Activities: [
                new("VictimContact", 0.4, "Branch manager confirmed the library wants the warning only, no charges."),
                new("RecordsRequest", 0.7, "Checked for earlier trespass warnings or reports involving Raymond Hollis: none."),
            ],
            Factors: [SolvabilityFactors.WitnessExists, SolvabilityFactors.SuspectNamed, SolvabilityFactors.SuspectLocated]),
        new("26-004530", Who.Persons, "CrimesAgainstPersons", null,
            null, null, null,
            CaseDispositions.ClearedByArrest,
            "Doyle arrested on probable cause the night of the assault; victim statement and bartender's account in the file.",
            Activities:
            [
                new("VictimContact", 0.1, "Took Tyler Simmons's statement and photographed the laceration; he wants to press charges."),
                new("WitnessInterview", 0.3, "Bartender confirmed Doyle threw the first punch; written statement to follow."),
            ],
            Asked: Ask.Waiting),
        new("26-004102", null, null, null, null, null, null,
            CaseDispositions.ClearedByArrest,
            "On-view possession arrest by patrol; no follow-up needed."),
        new("26-004377", null, null, null, null, null, null, null,
            "Minor collision; crash report filed and the uninsured driver cited at the scene. Nothing for investigations to follow up.",
            ScreenOutCode: CaseScreening.HandledByPatrol),
        new("26-004298", null, null, null, null, null, null, null,
            "Welfare check; resident safe, referred to adult protective services. No offense.",
            ScreenOutCode: CaseScreening.NonCriminal),
        // Assigned, one call to the victim, then nothing: the "No recent activity" queue's example.
        new("26-004466", Who.Persons, "CrimesAgainstPersons", "Harassment by a former acquaintance; the complainant asked about a protective order.",
            null, null, null, null, null,
            [
                new("VictimContact", 0.04, "Spoke with the complainant, who is keeping copies of the messages and will forward them."),
            ],
            [
                new("VictimContact", "Collect the copies of the messages from the complainant and screenshot the sender's profile.", -2, 6),
            ],
            Factors: [SolvabilityFactors.SuspectNamed, SolvabilityFactors.SuspectLocated, SolvabilityFactors.PhysicalEvidence]),
        // Left waiting for a supervisor to screen; only their opening times are moved back. The
        // shoplift has everything (and a citation already issued); the parcel theft has nothing.
        new("26-004571", null, null, null, null, null, null, null, null,
            Factors: [SolvabilityFactors.WitnessExists, SolvabilityFactors.SuspectNamed, SolvabilityFactors.SuspectLocated, SolvabilityFactors.PhysicalEvidence]),
        new("26-004583", null, null, null, null, null, null, null, null,
            Factors: [SolvabilityFactors.TraceableProperty]),
        new("26-004579", null, null, null, null, null, null, null, null,
            Factors: []),
    ];

    /// <summary>
    /// A filing with the prosecutor on a seeded case, for the incident's arrest. <paramref name="Outcome"/>
    /// is how far it got: a draft, filed and waiting, or accepted. Times are days before now.
    /// </summary>
    /// <param name="Checklist">Answers to the packet checklist by item value; items not listed stay unanswered.</param>
    /// <param name="LoggedAfterFiling">A log entry written after filing, so the case has something not yet disclosed.</param>
    private sealed record FilingStory(
        string IncidentNum,
        Who By,
        string Office,
        string Custody,
        string Outcome,
        double DraftedDaysAgo,
        double? FiledDaysAgo,
        string? Method,
        (string Item, string Answer, string? Note)[] Checklist,
        double? DecidedDaysAgo = null,
        string? CauseNumber = null,
        string? DecisionNote = null,
        Work? LoggedAfterFiling = null);

    /// <summary>
    /// The robbery waits in "To file" as a draft with the defendant in custody and the lab result to
    /// follow; the burglary was filed with the district attorney and has a log entry written since,
    /// so the visitor can disclose it; the assault was accepted by the county attorney before the
    /// investigator asked to close it.
    /// </summary>
    private static readonly FilingStory[] FilingStories =
    [
        new("26-004588", Who.Persons, "DistrictAttorney", CaseFilings.InCustody, CaseFilings.Draft, 0.1, null, null,
            [
                ("ProbableCauseAffidavit", CaseFilings.ChecklistIncluded, null),
                ("WrittenStatements", CaseFilings.ChecklistIncluded, "Clerk's recorded statement"),
                ("LabResults", CaseFilings.ChecklistPending, "Still-image comparison with the booking photo"),
                ("MediaIndex", CaseFilings.ChecklistIncluded, "Store video, counter and door cameras"),
            ]),
        new("26-004512", Who.Property, "DistrictAttorney", CaseFilings.InCustody, CaseFilings.Filed, 0.6, 0.4, CaseFilings.Portal,
            [
                ("ProbableCauseAffidavit", CaseFilings.ChecklistIncluded, null),
                ("Warrants", CaseFilings.ChecklistIncluded, "Arrest warrant, affidavit and return"),
                ("WrittenStatements", CaseFilings.ChecklistNotApplicable, null),
                ("RecordedStatements", CaseFilings.ChecklistNotApplicable, null),
                ("EvidenceList", CaseFilings.ChecklistIncluded, "Black duffel bag, seized at the arrest"),
                ("LabResults", CaseFilings.ChecklistIncluded, "Latent print comparison"),
                ("MediaIndex", CaseFilings.ChecklistIncluded, "Exterior camera footage, 02:40 to 03:05"),
                ("VictimImpact", CaseFilings.ChecklistPending, "Restitution figure requested from the store"),
                ("OffenseForms", CaseFilings.ChecklistNotApplicable, null),
            ],
            LoggedAfterFiling: new("VictimContact", 0, "Store manager called with the loss: $240 cash and $150 of medication. The written statement is to follow.")),
        new("26-004530", Who.Persons, "CountyAttorney", CaseFilings.OnBond, CaseFilings.Accepted, 1.6, 1.5, CaseFilings.HandDelivery,
            [
                ("ProbableCauseAffidavit", CaseFilings.ChecklistIncluded, null),
                ("WrittenStatements", CaseFilings.ChecklistIncluded, "Victim's and bartender's statements"),
                ("MediaIndex", CaseFilings.ChecklistIncluded, "Officer's body-worn video"),
                ("VictimImpact", CaseFilings.ChecklistIncluded, "Photos of the laceration"),
                ("Warrants", CaseFilings.ChecklistNotApplicable, null),
                ("LabResults", CaseFilings.ChecklistNotApplicable, null),
            ],
            DecidedDaysAgo: 1.2, CauseNumber: "M-26-01184", DecisionNote: "Accepted as filed; arraignment set for next month."),
    ];

    /// <summary>
    /// Plays a filing story once: only when the case has no filing yet, is held by the story's
    /// investigator and is being worked. Written through the aggregate as the investigator (who can't
    /// sign in), at the story's times, with the packet stored as sent.
    /// </summary>
    private static async Task<bool> FileAsync(
        IServiceProvider sp, AppDbContext db, Guid agencyId, FilingStory story, IReadOnlyDictionary<Who, Guid> detectives)
    {
        if (!detectives.TryGetValue(story.By, out var investigator))
            return false;

        var caseRecord = await db.Cases
            .Where(c => c.AgencyId == agencyId)
            .Where(c => db.Incidents.Any(i => i.Id == c.IncidentId && i.IncidentNum == story.IncidentNum))
            .FirstOrDefaultAsync();
        if (caseRecord is null || caseRecord.PrimaryInvestigatorUserId != investigator ||
            !CaseStatuses.IsWorking(caseRecord.Status) ||
            await db.CaseFilings.AnyAsync(f => f.CaseId == caseRecord.Id))
            return false;

        var arrest = await (
                from link in db.IncidentArrestLinks
                where link.IncidentId == caseRecord.IncidentId
                join a in db.Arrests on link.ArrestId equals a.Id
                where a.NameId != null
                select new { a.Id, NameId = a.NameId!.Value })
            .FirstOrDefaultAsync();
        var office = await db.PicklistItems
            .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.ProsecutorOffice && p.Value == story.Office)
            .Select(p => (Guid?)p.Id)
            .FirstOrDefaultAsync();
        if (arrest is null || office is null)
            return false;

        var chargeIds = await db.ArrestChargeLinks.Where(l => l.ArrestId == arrest.Id).Select(l => l.ChargeId).Distinct().ToListAsync();
        if (chargeIds.Count == 0)
            return false;

        var now = DateTime.UtcNow;
        // Exact offsets, so drafting, filing and the decision stay in order.
        DateTime Ago(double days)
        {
            var at = now.AddDays(-days);
            return new DateTime(at.Year, at.Month, at.Day, at.Hour, at.Minute, 0, DateTimeKind.Utc);
        }

        var details = await CaseFilingSupport.ResolveDetailsAsync(
            db, caseRecord, arrest.NameId, arrest.Id, office.Value, story.Custody,
            chargeIds.Select(id => new FilingChargeInput(id)).ToList(), currentUser: null, CancellationToken.None);

        var draftedAt = Ago(story.DraftedDaysAgo);
        var filing = caseRecord.StartFiling(1, details, investigator, draftedAt);
        var items = await CaseFilingSupport.ChecklistItemsAsync(db, agencyId, CancellationToken.None);
        filing.AnswerChecklist(
            CaseFilingSupport.MergeChecklist(items, null,
                story.Checklist.Select(c => new FilingChecklistInput(c.Item, c.Answer, c.Note)).ToList()),
            investigator, draftedAt);
        db.CaseFilings.Add(filing);

        if (story.FiledDaysAgo is { } filedDaysAgo && story.Method is { } method)
        {
            var filedAt = Ago(filedDaysAgo);
            var disclosable = await CaseDisclosableItems.ReadForAsync(db, sp.GetRequiredService<IMugshotStorageService>(), caseRecord, filing, CancellationToken.None);
            var disclosure = caseRecord.File(filing, method, null, certified: true, disclosable.Refs, checklistBlocks: false, investigator, filedAt);
            var packet = await FilingPacketBuilder.BuildAsync(
                db, sp.GetRequiredService<ICaseAssigneeDirectory>(), sp.GetRequiredService<IUserLookupService>(),
                sp.GetRequiredService<ICurrentUserContext>(), caseRecord, filing, disclosure, disclosable, disclosable, investigator, filedAt, CancellationToken.None);
            db.CaseFilingPackets.Add(filing.StorePacket(disclosure.Number, packet.Serialize(), filedAt));

            if (story.Outcome == CaseFilings.Accepted && story.DecidedDaysAgo is { } decidedDaysAgo)
            {
                caseRecord.RecordFilingDecision(filing, CaseFilings.Accepted, null, story.DecisionNote, story.CauseNumber,
                    null, otherFilingsWithProsecutor: false, investigator, Ago(decidedDaysAgo));
            }

            if (story.LoggedAfterFiling is { } work)
            {
                var at = Ago(0.12);
                db.CaseActivities.Add(caseRecord.LogActivity(work.Type, at, work.Summary, null, investigator, at.AddMinutes(20)));
            }
        }

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return true;
    }

    /// <summary>Creates the demo investigators (idempotent). They have no password and cannot sign in.</summary>
    public static async Task EnsureInvestigatorsAsync(
        UserManager<ApplicationUser> userMgr,
        RoleManager<IdentityRole> roleMgr,
        AuthDbContext authDb,
        Guid jurisdictionId,
        Guid agencyId)
    {
        if (!await roleMgr.RoleExistsAsync(RoleNames.Investigator))
            await roleMgr.CreateAsync(new IdentityRole(RoleNames.Investigator));

        foreach (var person in new[] { PropertyDetective, PersonsDetective })
        {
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
                var created = await userMgr.CreateAsync(user); // no password: assignable, never signed in to
                if (!created.Succeeded)
                    throw new InvalidOperationException(
                        $"Could not create demo investigator '{person.Email}': " +
                        string.Join("; ", created.Errors.Select(e => e.Description)));
                user = (await userMgr.FindByEmailAsync(person.Email))!;
                await userMgr.AddToRoleAsync(user, RoleNames.Investigator);
            }

            if (!await authDb.UserAgencies.AnyAsync(ua => ua.UserId == user.Id && ua.AgencyId == agencyId))
            {
                authDb.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, agencyId));
                await authDb.SaveChangesAsync();
            }
        }
    }

    /// <summary>How a history incident's case ended (<see cref="DemoHistory"/>): played on the case its report's approval opened.</summary>
    /// <param name="Team">"Property" or "Persons": the detective and unit a case that is worked goes to.</param>
    internal sealed record HistoryCase(string IncidentNum, string Team, DemoHistory.Outcome Outcome, string? Code, string Explanation);

    /// <summary>
    /// Finishes the year of history's cases (demo sprint S-c), each one only while untouched, as the seeded stories are: screened
    /// out at intake, or screened in and cleared, suspended or closed, then spread over the days since the report so no case of
    /// the history is dated the seeding day. A failure is logged and the rest go on.
    /// </summary>
    public static async Task PlayHistorySafelyAsync(
        IServiceProvider sp, AppDbContext db, Guid agencyId, IReadOnlyList<HistoryCase> cases, ILogger logger, CancellationToken stop = default)
    {
        if (cases.Count == 0)
            return;

        try
        {
            var sender = sp.GetRequiredService<ISender>();
            var userMgr = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var detectives = new Dictionary<Who, Guid>();
            foreach (var (who, person) in new[] { (Who.Property, PropertyDetective), (Who.Persons, PersonsDetective) })
            {
                if (await userMgr.FindByEmailAsync(person.Email) is { } user)
                    detectives[who] = Guid.Parse(user.Id);
            }

            var units = await db.OrgUnits.AsNoTracking()
                .Where(u => u.AgencyId == agencyId && u.Code != null)
                .ToDictionaryAsync(u => u.Code!, u => u.Id);

            foreach (var history in cases)
            {
                if (stop.IsCancellationRequested)
                    break;

                try
                {
                    await PlayHistoryCaseAsync(sender, db, agencyId, history, detectives, units);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Demo dataset: could not finish the history case on incident {IncidentNum}.", history.IncidentNum);
                }
                finally
                {
                    db.ChangeTracker.Clear();
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not finish the history cases.");
        }
    }

    private static async Task PlayHistoryCaseAsync(
        ISender sender, AppDbContext db, Guid agencyId, HistoryCase history,
        IReadOnlyDictionary<Who, Guid> detectives, IReadOnlyDictionary<string, Guid> units)
    {
        var incident = await db.Incidents.AsNoTracking()
            .Where(i => i.AgencyId == agencyId && i.IncidentNum == history.IncidentNum)
            .Select(i => new { i.Id, i.CreatedAt })
            .FirstOrDefaultAsync();
        if (incident is null)
            return;

        var caseRecord = await db.Cases.AsNoTracking().FirstOrDefaultAsync(c => c.IncidentId == incident.Id);
        if (caseRecord is null || caseRecord.Status != CaseStatus.Unassigned ||
            caseRecord.StatusChanges.Count != 1 || caseRecord.Assignments.Count != 0)
            return;

        var team = history.Team == "Persons" ? Who.Persons : Who.Property;
        var unit = team == Who.Persons ? "CrimesAgainstPersons" : "PropertyCrimes";
        var story = history.Outcome switch
        {
            DemoHistory.Outcome.ScreenedOut => new Story(history.IncidentNum, null, null, null, null, null, null, null,
                history.Explanation, ScreenOutCode: history.Code),
            DemoHistory.Outcome.ClearedByArrest => new Story(history.IncidentNum, team, unit, null, null, null, null,
                CaseDispositions.ClearedByArrest, history.Explanation),
            DemoHistory.Outcome.Suspended => new Story(history.IncidentNum, team, unit, null, null, null, history.Code,
                null, history.Explanation),
            _ => new Story(history.IncidentNum, team, unit, null, null, null, null, CaseDispositions.Unfounded, history.Explanation),
        };

        await PlayAsync(sender, db, caseRecord.Id, story, detectives, units);
        await SpreadHistoryAsync(db, caseRecord.Id, incident.CreatedAt);
    }

    /// <summary>
    /// Opens a case on every opened incident that has none (databases seeded before case
    /// management), then plays the story for untouched seeded cases and spreads their history
    /// over the days the dataset describes.
    /// </summary>
    public static async Task EnsureCasesAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        var sender = sp.GetRequiredService<ISender>();

        var withoutCase = await db.Incidents.AsNoTracking()
            .Where(i => i.AgencyId == agencyId && i.Status != RecordStatus.Draft)
            .Where(i => !db.Cases.Any(c => c.IncidentId == i.Id))
            .Select(i => i.Id)
            .ToListAsync();
        foreach (var id in withoutCase)
            await sender.Send(new OpenCaseCommand(id));

        var userMgr = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var detectives = new Dictionary<Who, Guid>();
        foreach (var (who, person) in new[] { (Who.Property, PropertyDetective), (Who.Persons, PersonsDetective) })
        {
            if (await userMgr.FindByEmailAsync(person.Email) is { } user)
                detectives[who] = Guid.Parse(user.Id);
        }

        // Cases are routed to units (roadmap 1.3): the agency gets the default investigative units if it has none.
        await sender.Send(new SeedDefaultOrgUnitsCommand());
        var units = await db.OrgUnits.AsNoTracking()
            .Where(u => u.AgencyId == agencyId && u.Code != null)
            .ToDictionaryAsync(u => u.Code!, u => u.Id);

        var scripted = 0;
        foreach (var story in Stories)
        {
            var incident = await db.Incidents.AsNoTracking()
                .Where(i => i.AgencyId == agencyId && i.IncidentNum == story.IncidentNum)
                .Select(i => new { i.Id, i.CreatedAt, i.CreatedBy })
                .FirstOrDefaultAsync();
            if (incident is null)
                continue;

            var caseRecord = await db.Cases.AsNoTracking().FirstOrDefaultAsync(c => c.IncidentId == incident.Id);
            if (caseRecord is null || caseRecord.Status != CaseStatus.Unassigned ||
                caseRecord.StatusChanges.Count != 1 || caseRecord.Assignments.Count != 0)
                continue;

            try
            {
                // The reporting officer answers the checklist when the report is opened, before screening.
                if (story.Factors is { } factors && incident.CreatedBy != Guid.Empty &&
                    !await db.CaseSolvabilityAssessments.AnyAsync(a => a.CaseId == caseRecord.Id))
                {
                    db.CaseSolvabilityAssessments.Add(caseRecord.AssessSolvability(factors, incident.CreatedBy, DateTime.UtcNow));
                    await db.SaveChangesAsync();
                }

                var played = await PlayAsync(sender, db, caseRecord.Id, story, detectives, units);
                var moved = await SpreadHistoryAsync(db, caseRecord.Id, incident.CreatedAt, story);
                if (played || moved)
                    scripted++;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not script the case on incident {IncidentNum}.", story.IncidentNum);
            }
        }

        await sender.Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.CaseActivityType));
        var logged = 0;
        foreach (var story in Stories.Where(s => s.Activities is { Length: > 0 }))
        {
            try
            {
                logged += await LogActivitiesAsync(db, agencyId, story);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not log activity on the case for incident {IncidentNum}.", story.IncidentNum);
            }
        }
        scripted += logged > 0 ? 1 : 0;

        var assigned = 0;
        foreach (var story in Stories.Where(s => s.Tasks is { Length: > 0 }))
        {
            try
            {
                assigned += await AssignTasksAsync(db, agencyId, story, detectives);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not assign tasks on the case for incident {IncidentNum}.", story.IncidentNum);
            }
        }
        scripted += assigned > 0 ? 1 : 0;

        await sender.Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.ProsecutorOffice));
        await sender.Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.FilingChecklistItem));
        var filed = 0;
        foreach (var story in FilingStories)
        {
            try
            {
                filed += await FileAsync(sp, db, agencyId, story, detectives) ? 1 : 0;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not file the case for incident {IncidentNum}.", story.IncidentNum);
                db.ChangeTracker.Clear();
            }
        }
        scripted += filed;

        if (withoutCase.Count > 0 || scripted > 0)
        {
            await sender.Send(new RebuildReadModelsCommand());
            logger.LogInformation("Demo dataset: opened {Opened} case(s) and scripted {Scripted}.", withoutCase.Count, scripted);
        }
    }

    /// <summary>
    /// Logs the story's activity on its case, once: only when the case has none yet and is held by
    /// an investigator. Written through the aggregate as the investigator (who can't sign in), with
    /// times spread between the assignment and now, or the suspension.
    /// </summary>
    private static async Task<int> LogActivitiesAsync(AppDbContext db, Guid agencyId, Story story)
    {
        var caseRecord = await db.Cases
            .Where(c => c.AgencyId == agencyId)
            .Where(c => db.Incidents.Any(i => i.Id == c.IncidentId && i.IncidentNum == story.IncidentNum))
            .FirstOrDefaultAsync();
        if (caseRecord?.PrimaryInvestigatorUserId is not { } investigator ||
            caseRecord.Status == CaseStatus.Closed ||
            await db.CaseActivities.AnyAsync(a => a.CaseId == caseRecord.Id))
            return 0;

        var now = DateTime.UtcNow;
        var start = caseRecord.AssignedAtUtc ?? caseRecord.OpenedAtUtc;
        var end = caseRecord.Status == CaseStatus.Suspended ? caseRecord.StatusChangedAtUtc : now.AddMinutes(-30);
        if (end <= start)
            end = now;

        var arrestedAt = await db.Arrests.AsNoTracking().Where(a => a.PrimaryIncidentId == caseRecord.IncidentId)
            .OrderBy(a => a.RecordNumber).Select(a => a.ArrestedAtUtc).FirstOrDefaultAsync();
        DateTime? previous = null;
        foreach (var (work, index) in story.Activities!.Select((w, i) => (w, i)))
        {
            var at = arrestedAt is { } arrested && work.FromArrest?.Invoke(arrested) is { } told && told > (previous ?? start) && told < end
                ? told
                : DuringTheDay(start + TimeSpan.FromTicks((long)((end - start).Ticks * work.At)), index, start, end, previous);
            previous = at;
            // Logged shortly after it was done, as an investigator would.
            if (work.Task is { } instructions && CaseStatuses.IsOpen(caseRecord.Status))
            {
                // Assigned to themselves a day or two before, due the day after it was done.
                var assignedAt = at.AddDays(-2) < start ? start : at.AddDays(-2);
                var task = caseRecord.AssignTask(
                    work.Type, instructions, investigator, AgencyDate(at).AddDays(1), investigator, assignedAt, AgencyDate(assignedAt));
                db.CaseTasks.Add(task);
                db.CaseActivities.Add(caseRecord.CompleteTask(task, at, work.Summary, null, investigator, at.AddMinutes(25)));
            }
            else
            {
                db.CaseActivities.Add(caseRecord.LogActivity(work.Type, at, work.Summary, null, investigator, at.AddMinutes(25)));
            }
        }

        await db.SaveChangesAsync();
        return story.Activities!.Length;
    }

    /// <summary>
    /// Gives the case its open tasks, once: only when it has no open tasks yet, is open and is held
    /// by an investigator. Assigned in the past through the aggregate, so a task can already be
    /// overdue today.
    /// </summary>
    private static async Task<int> AssignTasksAsync(AppDbContext db, Guid agencyId, Story story, IReadOnlyDictionary<Who, Guid> detectives)
    {
        var caseRecord = await db.Cases
            .Where(c => c.AgencyId == agencyId)
            .Where(c => db.Incidents.Any(i => i.Id == c.IncidentId && i.IncidentNum == story.IncidentNum))
            .FirstOrDefaultAsync();
        if (caseRecord?.PrimaryInvestigatorUserId is not { } investigator ||
            !CaseStatuses.IsOpen(caseRecord.Status) ||
            await db.CaseTasks.AnyAsync(t => t.CaseId == caseRecord.Id && t.Status == CaseTaskStatus.Open))
            return 0;

        var now = DateTime.UtcNow;
        var today = AgencyDate(now);
        var start = caseRecord.AssignedAtUtc ?? caseRecord.OpenedAtUtc;
        var count = 0;
        foreach (var chore in story.Tasks!)
        {
            var assignee = chore.For is { } who && detectives.TryGetValue(who, out var other) ? other : investigator;
            // Never before the case was assigned (a case opened this morning gets this morning's tasks).
            var assignedAt = DuringTheDay(now.AddDays(-chore.AssignedDaysAgo), count, start, now.AddMinutes(-30), null);
            if (assignedAt < start)
                assignedAt = start.AddMinutes(10 + count * 7) < now ? start.AddMinutes(10 + count * 7) : now;
            var due = today.AddDays(chore.DueInDays);
            if (due < AgencyDate(assignedAt))
                due = AgencyDate(assignedAt);
            db.CaseTasks.Add(caseRecord.AssignTask(chore.Type, chore.Instructions, assignee, due, investigator, assignedAt, AgencyDate(assignedAt)));
            count++;
        }

        await db.SaveChangesAsync();
        return count;
    }

    private static DateTime Latest(DateTime a, DateTime b) => a > b ? a : b;

    private static readonly TimeZoneInfo DemoZone = AgencyTimeZone.FromConfigValue(null);

    private static DateOnly AgencyDate(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, DemoZone));

    /// <summary>
    /// Moves a scripted time to working hours in the demo's Central time zone (15:00 to 22:00 UTC
    /// is 9 AM to 4 PM CST) on the same day, or the day before when that is still to come, and
    /// keeps entries in order. Falls back to the scripted time when the case's window is too
    /// short (a case opened this morning).
    /// </summary>
    private static DateTime DuringTheDay(DateTime at, int index, DateTime start, DateTime end, DateTime? previous)
    {
        var moved = DateTime.SpecifyKind(at.Date.AddHours(15).AddMinutes(index * 97 % 420), DateTimeKind.Utc);
        if (moved > end)
            moved = moved.AddDays(-1);
        if (moved < start || moved > end)
            moved = at;
        if (previous is { } p && moved <= p)
            moved = p.AddMinutes(45);
        if (moved > end)
            moved = end;
        return new DateTime(moved.Year, moved.Month, moved.Day, moved.Hour, moved.Minute, 0, DateTimeKind.Utc);
    }

    private static async Task<bool> PlayAsync(
        ISender sender, AppDbContext db, Guid caseId, Story story, IReadOnlyDictionary<Who, Guid> detectives, IReadOnlyDictionary<string, Guid> units)
    {
        var played = false;
        if (story.AssignTo is { } who && detectives.TryGetValue(who, out var detective))
        {
            Guid? unit = story.UnitValue is not null && units.TryGetValue(story.UnitValue, out var u) ? u : null;
            // A new case goes through screening: screened in and assigned in one step.
            await sender.Send(new ScreenInCaseCommand(caseId, unit, detective, story.AssignNote));
            played = true;
        }

        if (story.ScreenOutCode is not null)
        {
            await sender.Send(new ScreenOutCaseCommand(caseId, story.ScreenOutCode, story.Explanation!, story.VictimNotifiedBy));
            played = true;
        }

        if (story.Status is { } status)
        {
            await sender.Send(new ChangeCaseStatusCommand(caseId, status, story.StatusNote));
            played = true;
        }

        if (story.Asked is { } asked && story.AssignTo is { } asker && detectives.TryGetValue(asker, out var askerId) &&
            (story.SuspendCode ?? story.CloseCode) is not null)
        {
            await AskAsInvestigatorAsync(db, caseId, story, askerId);
            if (asked == Ask.Approved)
                await sender.Send(new ApproveCaseClosureCommand(caseId, story.ApprovalNote));
            return true;
        }

        if (story.SuspendCode is not null)
        {
            await sender.Send(new SuspendCaseCommand(caseId, story.SuspendCode, story.Explanation!));
            played = true;
        }

        if (story.CloseCode is not null)
        {
            await sender.Send(new CloseCaseCommand(caseId, story.CloseCode, story.Explanation!));
            played = true;
        }

        return played;
    }

    /// <summary>
    /// The investigator's request to suspend or close, written through the aggregate as them (they
    /// can't sign in, so the command can't run as them).
    /// </summary>
    private static async Task AskAsInvestigatorAsync(AppDbContext db, Guid caseId, Story story, Guid investigatorId)
    {
        var caseRecord = await db.Cases.SingleAsync(c => c.Id == caseId);
        var now = DateTime.UtcNow;
        if (story.SuspendCode is { } suspend)
        {
            caseRecord.RequestSuspension(suspend, story.Explanation!, investigatorId, now, openTaskCount: 0);
        }
        else
        {
            var hasArrest = await db.IncidentArrestLinks.AnyAsync(l => l.IncidentId == caseRecord.IncidentId);
            caseRecord.RequestClosure(story.CloseCode!, story.Explanation!, hasArrest, investigatorId, now, openTaskCount: 0);
        }
        await db.SaveChangesAsync();
        // The approval runs in its own context; don't keep a stale copy of the case tracked here.
        db.ChangeTracker.Clear();
    }

    /// <summary>
    /// The commands stamp everything "now". Move the case's opening to two hours after the report
    /// was written and space each later step a day or so apart (never into the future), keeping
    /// the order, so ages and the timeline read like a real case.
    /// </summary>
    private static async Task<bool> SpreadHistoryAsync(AppDbContext db, Guid caseId, DateTime incidentCreatedAt, Story? story = null)
    {
        var caseRecord = await db.Cases.SingleAsync(c => c.Id == caseId);
        var now = DateTime.UtcNow;
        var opened = incidentCreatedAt.AddHours(2);
        if (opened > now) opened = now;

        DateTime? assignedAt = null;
        var statusAt = opened;

        // Rows written by one command share a timestamp; keep them together. A request that waited
        // is two steps: when it was asked and when it was decided.
        var moves = new List<(DateTime At, Action<DateTime> Move)>();
        foreach (var s in caseRecord.StatusChanges)
            moves.Add((s.OnUtc, w => { db.Entry(s).Property(nameof(CaseStatusChange.OnUtc)).CurrentValue = w; statusAt = w; }));
        foreach (var a in caseRecord.Assignments)
            moves.Add((a.OnUtc, w => { db.Entry(a).Property(nameof(CaseAssignment.OnUtc)).CurrentValue = w; if (a.ToUserId is not null) assignedAt = w; }));
        foreach (var r in caseRecord.ClosureRequests)
        {
            moves.Add((r.RequestedAtUtc, w => db.Entry(r).Property(nameof(CaseClosureRequest.RequestedAtUtc)).CurrentValue = w));
            if (r.DecidedAtUtc is { } decided)
                moves.Add((decided, w => db.Entry(r).Property(nameof(CaseClosureRequest.DecidedAtUtc)).CurrentValue = w));
        }
        var steps = moves.GroupBy(x => x.At).OrderBy(g => g.Key).ToList();

        // A case still waiting in the queue was spread on an earlier start. One whose story was
        // just played (an older database where it waited) has new steps stamped "now" to place.
        if (caseRecord.OpenedAtUtc == opened && steps.Count <= 1)
            return false;

        var span = now - opened;
        var gap = steps.Count <= 1 ? TimeSpan.Zero : TimeSpan.FromTicks(Math.Min((story?.Gap ?? TimeSpan.FromDays(1.5)).Ticks, span.Ticks / steps.Count));

        for (var i = 0; i < steps.Count; i++)
        {
            var when = opened + gap * i;
            if (story?.StatusDaysAgo is { } daysAgo && i > 1 && i == steps.Count - 1)
                when = Latest(when, now.AddDays(-daysAgo));
            foreach (var (_, move) in steps[i])
                move(when);
        }

        // A request still waiting was asked yesterday, during the working day.
        foreach (var r in caseRecord.ClosureRequests.Where(r => r.IsPending))
            db.Entry(r).Property(nameof(CaseClosureRequest.RequestedAtUtc)).CurrentValue =
                DuringTheDay(now.AddDays(-1), 2, assignedAt ?? opened, now, null);

        // An approved request was asked for the same day, after the investigator's last work on the
        // case, rather than a whole step before the approval.
        foreach (var r in caseRecord.ClosureRequests.Where(r => r.DecidedAtUtc is not null && !r.WasSelfDecided))
        {
            var entry = db.Entry(r);
            var decidedAt = (DateTime)entry.Property(nameof(CaseClosureRequest.DecidedAtUtc)).CurrentValue!;
            entry.Property(nameof(CaseClosureRequest.RequestedAtUtc)).CurrentValue = decidedAt - TimeSpan.FromHours(5);
        }

        // The reporting officer's checklist answer: shortly after the case opened, before screening.
        var answeredAt = opened + (gap > TimeSpan.Zero ? TimeSpan.FromTicks(Math.Min(gap.Ticks / 3, TimeSpan.FromHours(1).Ticks)) : TimeSpan.FromMinutes(40));
        if (answeredAt > now) answeredAt = now;
        foreach (var assessment in await db.CaseSolvabilityAssessments.Where(a => a.CaseId == caseId).ToListAsync())
            db.Entry(assessment).Property(nameof(CaseSolvabilityAssessment.AssessedOnUtc)).CurrentValue = answeredAt;

        // A screening decision belongs with the step that recorded it: the first one after opening.
        if (caseRecord.ScreenedAtUtc is not null)
            db.Entry(caseRecord).Property(nameof(Case.ScreenedAtUtc)).CurrentValue = steps.Count > 1 ? opened + gap : opened;

        var entryCase = db.Entry(caseRecord);
        entryCase.Property(nameof(Case.OpenedAtUtc)).CurrentValue = opened;
        entryCase.Property(nameof(Case.StatusChangedAtUtc)).CurrentValue = statusAt;
        if (caseRecord.AssignedAtUtc is not null && assignedAt is not null)
            entryCase.Property(nameof(Case.AssignedAtUtc)).CurrentValue = assignedAt;
        if (caseRecord.ClosedAtUtc is not null)
            entryCase.Property(nameof(Case.ClosedAtUtc)).CurrentValue = statusAt;

        await db.SaveChangesAsync();
        // What the investigator was told of it (roadmap 4.4) happened then too.
        var toldAt = assignedAt ?? opened;
        await db.WorkNotices.IgnoreQueryFilters().Where(n => n.RecordId == caseId && n.Topic != WorkNoticeTopics.Task)
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.HappenedAtUtc, n => n.Topic == WorkNoticeTopics.Assignment ? toldAt : statusAt));
        return true;
    }
}

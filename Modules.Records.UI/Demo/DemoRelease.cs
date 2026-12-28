using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Release;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Fees;
using Modules.Records.Application.Release.Letters;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Records release on the demo (roadmap 1.19 PR 5, <c>Documents/specs/1.19-records-release.md</c>, "UI"), every person and
/// requester in it made up:
/// <list type="bullet">
/// <item>a records clerk, Jordan Pell (an account with no password: never signed in to, like the demo investigators), who
/// prepares;</item>
/// <item>the demo agency's Supervisor role, which visitors hold, given <c>release.prepare</c> and <c>release.issue</c>, as an
/// agency would on its Roles page, so a visitor can work the workbench and issue (the agency's default separation still
/// keeps whoever prepared a copy from issuing it);</item>
/// <item>a stalking report whose victim chose a pseudonym (Texas: CCP ch. 58, subch. D), with one of its duties done and the
/// prosecutor's notice outstanding;</item>
/// <item>two requests near their deadline, both assigned to the clerk: a news outlet's for the basic information about the
/// stalking report, with a copy the clerk prepared and decided for a visitor to issue, and an insurer's for the car
/// break-in report, with no copy yet and one letter the clerk sent: more time is needed, with the day and hour the report
/// will be ready (roadmap 3.4, <c>Documents/specs/3.4-letters-and-fees.md</c>);</item>
/// <item>a law office's request for a year of burglary reports, whose cost the clerk estimated at the demo agency's rates (the
/// state's own, confirmed by the demo admin) and sent as its statement letter: a visitor records the answer, asks for the
/// deposit and writes down what was paid.</item>
/// </list>
/// Runs until the agency has the three seeded requests, the news outlet's has its copy, the insurer's its letter and the law
/// office's its statement (or a visitor closed one of the last two, which then takes none); after that, nothing it seeded is
/// touched again (a visitor's issue, an administrator's change to the role, stay). While any of them is missing, a start
/// also gives the Supervisor role its two permissions again. Each piece is found, or finished, before
/// it is made, so a start that failed part way (the module switched off, say) is finished by a later one.
/// </summary>
internal static class DemoRelease
{
    internal sealed record Person(string Email, string FirstName, string LastName);

    internal static readonly Person Clerk = new("records.clerk@demo.authorityrecords.dev", "Jordan", "Pell");

    /// <summary>The CAD number that marks the seeded stalking report, so a later start finds it rather than making another.</summary>
    internal const string StalkingCfs = "CFS-26-019160";

    /// <summary>The car break-in report the insurer asks for (<see cref="DemoDataset"/>).</summary>
    internal const string CarBreakInNumber = "26-004583";

    internal const string Pseudonym = "M.V.";

    /// <summary>How many days before the seeding day the stalking was reported, and the victim's form arrived the next day.</summary>
    private const int OccurredDaysAgo = 20;

    /// <summary>The requesters, by whom the seeded requests are found again.</summary>
    internal const string MediaRequester = "Avery Quill";
    internal const string InsurerRequester = "Rowan Pike";
    internal const string AttorneyRequester = "Marlow Teague";

    /// <summary>The permissions the demo agency's Supervisor role gains (spec "UI": the seeder gives the visitor's role release.issue).</summary>
    internal static readonly string[] SupervisorGains = [Permissions.ReleasePrepare, Permissions.ReleaseIssue];

    /// <summary>Creates the records clerk, in the Records role, with the demo agency (idempotent).</summary>
    public static async Task EnsureClerkAsync(
        UserManager<ApplicationUser> userMgr, RoleManager<IdentityRole> roleMgr, AuthDbContext authDb, Guid jurisdictionId, Guid agencyId)
    {
        if (!await roleMgr.RoleExistsAsync(RoleNames.Records))
            await roleMgr.CreateAsync(new IdentityRole(RoleNames.Records));

        var user = await userMgr.FindByEmailAsync(Clerk.Email);
        if (user is null)
        {
            user = new ApplicationUser
            {
                UserName = Clerk.Email,
                Email = Clerk.Email,
                EmailConfirmed = true,
                FirstName = Clerk.FirstName,
                LastName = Clerk.LastName,
                IsActive = true,
                JurisdictionId = jurisdictionId,
                AgencyId = agencyId,
            };
            var created = await userMgr.CreateAsync(user); // no password: never signed in to
            if (!created.Succeeded)
                throw new InvalidOperationException(
                    $"Could not create the demo records clerk: {string.Join("; ", created.Errors.Select(e => e.Description))}");
            user = (await userMgr.FindByEmailAsync(Clerk.Email))!;
            await userMgr.AddToRoleAsync(user, RoleNames.Records);
        }

        if (!await authDb.UserAgencies.AnyAsync(ua => ua.UserId == user.Id && ua.AgencyId == agencyId))
        {
            authDb.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, agencyId));
            await authDb.SaveChangesAsync();
        }
    }

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        try
        {
            if (await SeededAsync(db, agencyId))
                return;
            await GrantSupervisorAsync(sp, db, jurisdictionId, agencyId);
            var (incidentId, victimInvolvementId) = await EnsureStalkingReportAsync(sp, db, jurisdictionId, agencyId);
            await EnsurePseudonymAsync(sp, db, victimInvolvementId);
            await EnsureFeeSettingsAsync(sp, db, agencyId);
            await AsClerkAsync(sp, (clerkSp, clerkId) => SeedRequestsAsync(clerkSp, db, agencyId, clerkId, incidentId, logger));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not add the records release requests.");
        }
    }

    /// <summary>
    /// The seeded requests are there, the news outlet's has a copy, and the insurer's a sent letter and the law office's a sent
    /// statement, or no more room for one because it was closed (<see cref="EnsureLetterAsync"/>, <see cref="EnsureStatementAsync"/>): the
    /// seed is done.
    /// </summary>
    private static async Task<bool> SeededAsync(AppDbContext db, Guid agencyId)
    {
        var seeded = await db.ReleaseRequests.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.AgencyId == agencyId && (r.RequesterName == MediaRequester || r.RequesterName == InsurerRequester || r.RequesterName == AttorneyRequester))
            .Select(r => new { r.Id, r.RequesterName, r.Status })
            .ToListAsync();
        var media = seeded.FirstOrDefault(r => r.RequesterName == MediaRequester);
        var insurer = seeded.FirstOrDefault(r => r.RequesterName == InsurerRequester);
        var attorney = seeded.FirstOrDefault(r => r.RequesterName == AttorneyRequester);
        return media is not null && insurer is not null && attorney is not null
               && await db.ReleaseCopies.IgnoreQueryFilters().AnyAsync(c => c.RequestId == media.Id)
               && (insurer.Status == ReleaseRequests.Closed
                   || await db.ReleaseLetters.IgnoreQueryFilters().AnyAsync(l => l.RequestId == insurer.Id && l.Status == ReleaseLetters.Sent))
               && (attorney.Status == ReleaseRequests.Closed
                   || await db.ReleaseFeeStatements.IgnoreQueryFilters().AnyAsync(s => s.RequestId == attorney.Id && s.Status == ReleaseFeeStatements.Sent));
    }

    /// <summary>
    /// Gives the demo agency's Supervisor role the permissions to prepare and issue (D23 makes them restricted access, so no
    /// role holds them unless an agency adds them). Written to the role's row directly, as an operator does with the runbook,
    /// because the demo admin does not hold them and so may not add them (D37); the row's change is audited all the same.
    /// </summary>
    private static Task GrantSupervisorAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId) =>
        GrantSupervisorAsync(sp, db, jurisdictionId, agencyId, SupervisorGains);

    /// <summary>
    /// Gives the demo agency's Supervisor role <paramref name="gains"/> it does not hold, keeping every grant it has and its
    /// scope: written to the role's row as <see cref="GrantSupervisorAsync(IServiceProvider, AppDbContext, Guid, Guid)"/> says,
    /// for the restricted permissions the demo lets a visitor try (records release here, NIBRS submissions in
    /// <see cref="DemoNibrsSubmissions"/>). A role that holds them all is left alone.
    /// </summary>
    internal static async Task GrantSupervisorAsync(
        IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, IReadOnlyCollection<string> gains)
    {
        // The default grants as stored, scopes included (roadmap 1.3, PR 6 narrows some of the Supervisor's).
        var defaults = RoleGrants.StoredDefaults(RoleNames.Supervisor).ToArray();
        var row = await db.AgencyRoles.FirstOrDefaultAsync(r => r.AgencyId == agencyId && r.RoleName == RoleNames.Supervisor);
        var fallback = row is null ? defaults : RoleGrants.StoredFallback(row).ToArray();
        var current = row?.EffectivePermissions(fallback) ?? AgencyRolePermissionNames(defaults);
        if (gains.All(current.Contains))
            return;
        if (row is null)
        {
            row = AgencyRole.Create(jurisdictionId, agencyId, RoleNames.Supervisor);
            db.AgencyRoles.Add(row);
        }
        // The grants as stored, so a scope narrower than agency (roadmap 1.3, PR 5) is kept, not widened back.
        row.SetPermissions([.. row.EffectiveGrants(fallback), .. gains.Where(p => !current.Contains(p))], defaults, fallback);
        await db.SaveChangesAsync();
        sp.GetRequiredService<IAgencyRolePermissions>().Invalidate(agencyId);
    }

    private static IReadOnlySet<string> AgencyRolePermissionNames(IEnumerable<string> grants)
        => grants.Select(AgencyRole.PermissionOf).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The stalking report, its victim and the former partner she names, approved. Made once and found after by its CAD
    /// number; while it is still a draft (a start that failed part way), each missing part is added before it is approved.
    /// </summary>
    private static async Task<(Guid IncidentId, Guid VictimInvolvementId)> EnsureStalkingReportAsync(
        IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId)
    {
        var details = new IncidentDetails
        {
            IncidentNum = string.Empty, // the agency's next number
            LocalNum = string.Empty,
            Description = "Stalking: Marisol Venn reports that a former partner has repeatedly followed her and waited near her bus stop.",
            CFSNum = StalkingCfs,
        };
        // An evening twenty days ago, on the agency's clock: before the form and both requests, which arrive at most fifteen
        // calendar days ago (nine business days, a holiday week included). Reported an hour later (post-MVP item 2).
        var occurredOn = TimeZoneInfo.ConvertTimeToUtc(Today().AddDays(-OccurredDaysAgo).ToDateTime(new TimeOnly(18, 40)), Zone);
        var incident = await FindReportAsync(db, agencyId);
        // Written by the officer who speaks in it, unless a start that failed part way (or an older one) had the demo admin make it.
        var admin = sp.GetRequiredService<ISender>();
        await using var chen = await DemoOfficers.SignedInAsync(sp, DemoOfficers.Chen.Email);
        await using var thompson = await DemoOfficers.SignedInAsync(sp, DemoOfficers.Thompson.Email);
        var (officer, sergeant) = (chen.ServiceProvider.GetRequiredService<ISender>(), thompson.ServiceProvider.GetRequiredService<ISender>());
        var chenId = Guid.Parse((await sp.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(DemoOfficers.Chen.Email))!.Id);
        var sender = incident is null || incident.CreatedBy == chenId ? officer : admin;
        if (incident is null)
        {
            var recordNumber = await sender.Send(new CreateIncidentCommand(details, ReportedOn: occurredOn.AddHours(1)));
            incident = await db.Incidents.AsNoTracking().Where(i => i.RecordNumber == recordNumber && i.AgencyId == agencyId)
                .Select(i => new Report(i.Id, i.IncidentNum, i.Status, i.ReviewStatus, i.LocationId, i.CreatedBy)).SingleAsync();
        }
        var id = incident.Id;
        var victimRole = await RoleAsync(db, agencyId, "Victim");

        if (incident.Status == RecordStatus.Draft && incident.ReviewStatus != ReviewStatuses.Pending)
        {
            if (incident.LocationId is null)
            {
                // An intersection already in the dataset: nobody's home, so no protected person's address.
                var locationId = await db.Locations.AsNoTracking()
                    // One street text in a database seeded before roadmap 1.12 PR 8.
                    .Where(l => l.JurisdictionId == jurisdictionId
                        && ((l.StreetAddress == "14th" && l.CrossStreetName == "H") || l.StreetAddress == "14th St & H Ave"))
                    .OrderBy(l => l.RecordNumber)
                    .Select(l => (Guid?)l.Id).FirstOrDefaultAsync();
                var stalking = await db.Charges.AsNoTracking()
                    .Where(c => c.OffenseName.ToLower() == "stalking")
                    .OrderByDescending(c => c.DpsListVersion != null)
                    .Select(c => (Guid?)c.Id).FirstOrDefaultAsync();
                var charged = stalking is { } chargeId && await db.IncidentChargeLinks.AnyAsync(l => l.IncidentId == id && l.ChargeId == chargeId);
                var version = await db.Incidents.AsNoTracking()
                    .Where(i => i.Id == id).Select(i => i.ContentVersion).SingleAsync();
                await sender.Send(new SaveIncidentPageCommand(
                    id, details with { IncidentNum = incident.IncidentNum },
                    LocationId: locationId,
                    OccurredOn: occurredOn,
                    ChargeIdsToAdd: stalking is { } toAdd && !charged ? [toAdd] : null,
                    ExpectedVersion: version));
            }

            if (!await db.NarrativeLinks.AnyAsync(l => l.OwnerType == NarrativeOwnerTypes.Incident && l.OwnerId == id))
                await sender.Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, id, "Initial report",
                    "I (Ofc. M. Chen #231) met the complainant, Marisol Venn, who reports that her former partner, Garrick Tolliver, has " +
                    "followed her from work to the bus stop at 14th St and H Ave on at least four evenings in the past two weeks, and has sent " +
                    "messages saying he is watching her. She is afraid for her safety. She can be reached at 972-555-0188.\n\n" +
                    "She was given the crime victim information and chose a pseudonym on the form provided. Screenshots of the messages " +
                    "were collected. The report is forwarded to investigations for follow-up.",
                    KindId: await DemoNarrativeKinds.ForAsync(db, NarrativeOwnerTypes.Incident, id)));

            // Linking the same name in the same role again finds the link already made.
            var victim = await NameAsync(sender, db, jurisdictionId, agencyId, "Venn", "Marisol", "Ines", "F", new DateTime(1990, 4, 17), "972-555-0188");
            var partner = await NameAsync(sender, db, jurisdictionId, agencyId, "Tolliver", "Garrick", "Dean", "M", new DateTime(1986, 9, 2), null);
            await sender.Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, id, victim, victimRole));
            await sender.Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, id, partner, await RoleAsync(db, agencyId, "Suspect")));
            await DemoDataset.ApproveAsync(db, id, sender, sergeant);
        }
        // A start that stopped between the two halves left it waiting.
        else if (incident.Status == RecordStatus.Draft)
            await DemoDataset.ApproveSubmittedAsync(db, id, sergeant);

        var involvementId = await db.NameInvolvements.AsNoTracking()
            .Where(i => i.OwnerType == InvolvementOwnerTypes.Incident && i.OwnerId == id && i.RoleId == victimRole && i.UnlinkedAtUtc == null)
            .Select(i => i.Id).FirstAsync();
        return (id, involvementId);
    }

    private sealed record Report(Guid Id, string IncidentNum, RecordStatus Status, string ReviewStatus, Guid? LocationId, Guid CreatedBy);

    private static Task<Report?> FindReportAsync(AppDbContext db, Guid agencyId) =>
        db.Incidents.AsNoTracking()
            .Where(i => i.AgencyId == agencyId && i.CFSNum == StalkingCfs)
            .OrderBy(i => i.RecordNumber)
            .Select(i => new Report(i.Id, i.IncidentNum, i.Status, i.ReviewStatus, i.LocationId, i.CreatedBy))
            .FirstOrDefaultAsync();

    /// <summary>
    /// The victim's pseudonym (subch. D brings two duties): the copy of the form given to her, the prosecutor's notice
    /// outstanding. A pseudonym already there gets the given copy if a start failed before recording it.
    /// </summary>
    private static async Task EnsurePseudonymAsync(IServiceProvider sp, AppDbContext db, Guid victimInvolvementId)
    {
        var sender = sp.GetRequiredService<ISender>();
        var formReceivedOn = Today().AddDays(1 - OccurredDaysAgo);
        var existing = await db.VictimPseudonyms.AsNoTracking()
            .FirstOrDefaultAsync(p => p.InvolvementId == victimInvolvementId && p.WithdrawnAtUtc == null);
        var id = existing?.Id ?? await sender.Send(new RecordVictimPseudonymCommand(
            victimInvolvementId, Pseudonym, VictimPseudonyms.StalkingRecordingIndecentAssault, null, formReceivedOn));
        if (existing is null || existing.DutiesDone.All(d => d.Duty != VictimPseudonyms.VictimGivenCopy))
            await sender.Send(new RecordPseudonymDutyCommand(id, null, VictimPseudonyms.VictimGivenCopy,
                existing?.FormReceivedOn ?? formReceivedOn, "Given to the victim when she completed the form."));
    }

    /// <summary>
    /// The requests, as the clerk logs and works them, and the basic information copy she decides; each found before it
    /// is made. A copy still being prepared by the clerk alone is decided in full (a start that failed part way); one a visitor
    /// has worked on is left to them.
    /// </summary>
    private static async Task SeedRequestsAsync(
        IServiceProvider sp, AppDbContext db, Guid agencyId, Guid clerkId, Guid stalkingId, ILogger logger)
    {
        var sender = sp.GetRequiredService<ISender>();
        var settings = await ReleaseSettings.ReadAsync(db, agencyId, CancellationToken.None);

        // A news outlet's request for the basic information about the stalking report: due in two or three business days.
        var mediaId = await RequestIdAsync(db, agencyId, MediaRequester);
        if (mediaId is null)
        {
            mediaId = (await sender.Send(new LogReleaseRequestCommand(
                MediaRequester, "Demo County Courier", "newsdesk@example.com", ReleaseRequests.Media, ReleaseRequests.Email,
                "Basic information about the stalking reported near 14th St and H Ave.",
                ReceivedAt(settings, businessDaysAgo: 8), null, [stalkingId], null))).Id;
        }
        await AssignAsync(sender, db, mediaId.Value, clerkId);

        // An insurer's request for the car break-in report: due a business day sooner, nothing prepared yet.
        var insurerId = await RequestIdAsync(db, agencyId, InsurerRequester);
        if (insurerId is null)
        {
            var carBreakIn = await db.Incidents.AsNoTracking()
                .Where(i => i.AgencyId == agencyId && i.IncidentNum == CarBreakInNumber)
                .Select(i => (Guid?)i.Id).FirstOrDefaultAsync();
            insurerId = (await sender.Send(new LogReleaseRequestCommand(
                InsurerRequester, "Example Mutual Insurance", "claims@example.com", ReleaseRequests.Insurer, ReleaseRequests.Portal,
                "The police report of the theft from our insured's vehicle at an apartment lot on E Marlow St, for a claim.",
                ReceivedAt(settings, businessDaysAgo: 9), null, carBreakIn is { } id ? [id] : null, null))).Id;
        }
        await AssignAsync(sender, db, insurerId.Value, clerkId);
        await EnsureLetterAsync(sender, db, insurerId.Value);

        // A law office's request for a year of reports: large enough that its cost goes out as an itemized statement.
        var attorneyId = await RequestIdAsync(db, agencyId, AttorneyRequester)
            ?? (await sender.Send(new LogReleaseRequestCommand(
                AttorneyRequester, "Example Law Office", "records@example.com", ReleaseRequests.Attorney, ReleaseRequests.Email,
                "Every burglary report taken in the last twelve months, on paper.",
                ReceivedAt(settings, businessDaysAgo: 1), null, null, null))).Id;
        await AssignAsync(sender, db, attorneyId, clerkId);
        await EnsureStatementAsync(sender, db, attorneyId);

        // The clerk prepares the basic information copy and decides every item, so a visitor (not its preparer) can issue it.
        var copyId = await db.ReleaseCopies.AsNoTracking().Where(c => c.RequestId == mediaId).Select(c => (Guid?)c.Id).FirstOrDefaultAsync()
                     ?? await sender.Send(new CreateReleaseCopyCommand(mediaId.Value, stalkingId, ReleaseCopies.BasicInformation));
        var copy = await sender.Send(new GetReleaseCopyQuery(copyId))
            ?? throw new InvalidOperationException("The seeded copy could not be read back.");
        var preparers = (await db.ReleaseCopies.AsNoTracking().SingleAsync(c => c.Id == copyId)).Preparers;
        if (copy.Status != ReleaseCopies.Draft || copy.Undecided == 0 || preparers.Any(p => p.UserId != clerkId))
            return;

        var confirmations = copy.RequiredConfirmations
            .Where(c => !c.Confirmed && c.Key != "unreadable" && !c.Key.StartsWith("module.", StringComparison.Ordinal))
            .Select(c => new ReleaseConfirmationEntry(ReleaseCopies.AgeConfirmation, c.Key))
            .ToList();
        var decisions = new List<ReleaseDecisionEntry>();
        foreach (var e in copy.Sections.SelectMany(s => s.Elements))
        {
            if (e.Protection is "Withheld" or "Unreadable" || (e.Decision is not null && !e.ChangedSinceDecided))
                continue;
            if (e.Protection == "NeedsLocationConfirmation" && !e.Confirmed && e.ConfirmationKey is { } location)
                confirmations.Add(new ReleaseConfirmationEntry(ReleaseCopies.LocationConfirmation, location));
            if (e.Protection == "NeedsAgeConfirmation" && !e.Confirmed && e.ConfirmationKey is { } person)
                confirmations.Add(new ReleaseConfirmationEntry(ReleaseCopies.AgeConfirmation, person));
            // The description names the victim: the system replaces her name with the pseudonym, and the clerk read the rest.
            decisions.Add(new ReleaseDecisionEntry(e.Key, ReleaseCopies.Included, null, null, Reviewed: e.IsFreeText, Spans: null));
        }
        await sender.Send(new SetReleaseCopyDecisionsCommand(copyId, Guid.Parse(copy.Version), decisions,
            confirmations.DistinctBy(c => (c.Kind, c.Key)).ToList()));
        logger.LogInformation("Demo dataset: seeded the records requests and a copy ready to issue.");
    }

    /// <summary>
    /// The insurer's request has one letter the clerk wrote and sent: more time is needed, with the day and hour the report
    /// will be ready, so the request page shows a letter, its step and the promised date. Each step is taken only while it is
    /// still to do, so a start that failed part way is finished by a later one; a letter a visitor wrote is left alone.
    /// </summary>
    private static async Task EnsureLetterAsync(ISender sender, AppDbContext db, Guid requestId)
    {
        if (await db.ReleaseRequests.AsNoTracking().AnyAsync(r => r.Id == requestId && r.Status == ReleaseRequests.Closed))
            return;
        var letters = await db.ReleaseLetters.AsNoTracking().Where(l => l.RequestId == requestId)
            .OrderBy(l => l.Sequence).Select(l => new { l.Id, l.Kind, l.Status }).ToListAsync();
        if (letters.Any(l => l.Status == ReleaseLetters.Sent))
            return;
        var open = letters.FirstOrDefault(l => l.Kind == ReleaseLetters.MoreTime && l.Status is ReleaseLetters.Draft or ReleaseLetters.Final);
        var letterId = open?.Id ?? await sender.Send(new StartReleaseLetterCommand(requestId, ReleaseLetters.MoreTime));

        var letter = await sender.Send(new GetReleaseLetterQuery(requestId, letterId))
            ?? throw new InvalidOperationException("The seeded letter could not be read back.");
        if (letter.Status == ReleaseLetters.Draft)
        {
            // Ready a week and a half out, at nine in the morning: after the request's tenth business day, which is why the letter is written.
            await sender.Send(new SaveReleaseLetterCommand(requestId, letterId, Guid.Parse(letter.Version), letter.RecipientName, letter.Address,
                "Theft from a vehicle, E Marlow St", "The officer's supplement about the recovered property is still being reviewed and belongs with the report.",
                Today().AddDays(10), new TimeOnly(9, 0), null, null, false, letter.SignerUserId));
            letter = (await sender.Send(new GetReleaseLetterQuery(requestId, letterId)))!;
            await sender.Send(new FinalizeReleaseLetterCommand(requestId, letterId, Guid.Parse(letter.Version), TextChecked: true, letter.TextFingerprint));
            letter = (await sender.Send(new GetReleaseLetterQuery(requestId, letterId)))!;
        }
        if (letter.Status == ReleaseLetters.Final)
            await sender.Send(new MarkReleaseLetterSentCommand(requestId, letterId, Guid.Parse(letter.Version), Today(), ReleaseLetters.Email));
    }

    /// <summary>
    /// The demo agency's rates for copies, the state's own, and that it has more than 15 full-time employees: each through the
    /// settings command while unset, as an administrator confirms them. A change the administrator makes stays.
    /// </summary>
    private static async Task EnsureFeeSettingsAsync(IServiceProvider sp, AppDbContext db, Guid agencyId)
    {
        var sender = sp.GetRequiredService<ISender>();
        foreach (var (key, value) in new[]
                 {
                     (ConfigurationKeys.ReleaseFeeRates, ReleaseFeeRules.Texas.StateRates.ToString()),
                     (ConfigurationKeys.ReleaseLargeStaff, NibrsSettings.Yes),
                 })
        {
            if (!await db.AgencyConfigurations.IgnoreQueryFilters().AnyAsync(c => c.AgencyId == agencyId && c.Key == key))
                await sender.Send(new SetAgencyConfigurationCommand(key, value));
        }
        db.ChangeTracker.Clear();
    }

    /// <summary>
    /// The law office's request has one estimate, sent today as its statement letter, with the answer still to come. Each step is
    /// taken only while it is still to do, so a start that failed part way is finished by a later one; a statement a visitor made
    /// or changed is left alone.
    /// </summary>
    private static async Task EnsureStatementAsync(ISender sender, AppDbContext db, Guid requestId)
    {
        if (await db.ReleaseRequests.AsNoTracking().AnyAsync(r => r.Id == requestId && r.Status == ReleaseRequests.Closed)
            || await db.ReleaseFeeStatements.AsNoTracking().AnyAsync(s => s.RequestId == requestId && s.Status == ReleaseFeeStatements.Sent))
        {
            return;
        }
        var estimate = await db.ReleaseFeeStatements.AsNoTracking()
            .Where(s => s.RequestId == requestId && s.Kind == ReleaseFeeStatements.Estimate && s.Status == ReleaseFeeStatements.Draft)
            .OrderBy(s => s.Sequence).Select(s => new { s.Id, s.ContentVersion, s.LetterId }).FirstOrDefaultAsync();
        if (estimate is null)
        {
            // 640 pages, three hours and the overhead: $118.00, over the $100 above which a deposit may be asked for.
            var made = await sender.Send(new StartReleaseFeeStatementCommand(requestId, ReleaseFeeStatements.Estimate,
                [
                    new(ReleaseFees.StandardPage, 640, Note: "At the demo agency's rates"),
                    new(ReleaseFees.Labor, 12, Purpose: ReleaseFees.LocateAndCopy),
                ],
                LessCostlyWay: "you may look at the reports at the front counter, by appointment"));
            estimate = new { made.Id, ContentVersion = Guid.Parse(made.Version), LetterId = (Guid?)null };
        }
        var letterId = estimate.LetterId ?? await sender.Send(new StartReleaseFeeLetterCommand(requestId, estimate.Id, estimate.ContentVersion));
        var letter = await sender.Send(new GetReleaseLetterQuery(requestId, letterId))
            ?? throw new InvalidOperationException("The seeded statement letter could not be read back.");
        if (letter.Status == ReleaseLetters.Draft)
        {
            await sender.Send(new FinalizeReleaseLetterCommand(requestId, letterId, Guid.Parse(letter.Version), TextChecked: true, letter.TextFingerprint));
            letter = (await sender.Send(new GetReleaseLetterQuery(requestId, letterId)))!;
        }
        if (letter.Status == ReleaseLetters.Final)
            await sender.Send(new MarkReleaseLetterSentCommand(requestId, letterId, Guid.Parse(letter.Version), Today(), ReleaseLetters.Email));
    }

    private static Task<Guid?> RequestIdAsync(AppDbContext db, Guid agencyId, string requester) =>
        db.ReleaseRequests.AsNoTracking()
            .Where(r => r.AgencyId == agencyId && r.RequesterName == requester)
            .OrderBy(r => r.Year).ThenBy(r => r.Number)
            .Select(r => (Guid?)r.Id)
            .FirstOrDefaultAsync();

    /// <summary>Assigns a seeded request to the clerk unless it is assigned already (a visitor's choice stays).</summary>
    private static async Task AssignAsync(ISender sender, AppDbContext db, Guid requestId, Guid userId)
    {
        var request = await db.ReleaseRequests.AsNoTracking().Where(r => r.Id == requestId)
            .Select(r => new { r.ContentVersion, r.AssignedToUserId, r.Status }).SingleAsync();
        if (request.AssignedToUserId is null && request.Status != ReleaseRequests.Closed)
            await sender.Send(new AssignReleaseRequestCommand(requestId, request.ContentVersion, userId));
    }

    /// <summary>A morning <paramref name="businessDaysAgo"/> business days before today on the agency's calendar, as a UTC instant.</summary>
    private static DateTime ReceivedAt(ReleaseSettings settings, int businessDaysAgo)
    {
        var day = Today();
        for (var counted = 0; counted < businessDaysAgo;)
        {
            day = day.AddDays(-1);
            if (settings.Calendar.IsBusinessDay(day))
                counted++;
        }
        return TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(9, 40)), Zone);
    }

    private static readonly TimeZoneInfo Zone = AgencyTimeZone.FromConfigValue(ConfigurationKeys.DefaultTimeZoneId);

    private static DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, Zone));

    internal static async Task<Guid> RoleAsync(AppDbContext db, Guid agencyId, string value) =>
        await db.PicklistItems.AsNoTracking()
            .Where(p => p.PicklistType == PicklistTypes.NameInvolvementRole && p.Value == value && p.IsActive && p.AgencyId == agencyId)
            .Select(p => p.Id).FirstAsync();

    internal static async Task<Guid> NameAsync(
        ISender sender, AppDbContext db, Guid jurisdictionId, Guid agencyId, string last, string first, string middle, string sex,
        DateTime dateOfBirth, string? phone)
    {
        var existing = await db.Names.AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null)
            .Where(n => n.LastOrBusinessName.ToUpper() == last.ToUpper() && n.FirstName != null && n.FirstName.ToUpper() == first.ToUpper())
            .OrderBy(n => n.RecordNumber)
            .Select(n => (Guid?)n.Id).FirstOrDefaultAsync();
        if (existing is { } id)
            return id;

        async Task<Guid?> Pick(string type, string value) => await db.PicklistItems.AsNoTracking()
            .Where(p => p.PicklistType == type && p.Value == value && p.IsActive && p.AgencyId == agencyId)
            .Select(p => (Guid?)p.Id).FirstOrDefaultAsync();

        var created = await sender.Send(new CreateNameCommand(
            NameTypes.Person, last, first, middle, await Pick(PicklistTypes.Sex, sex), await Pick(PicklistTypes.Race, "W"),
            dateOfBirth, null, null, null, null, null, null, null, null, null, null, null, IsCitizen: true, DeceasedDate: null,
            PrimaryPhone: phone));
        return await db.Names.AsNoTracking().Where(n => n.RecordNumber == created.RecordNumber && n.JurisdictionId == jurisdictionId)
            .Select(n => n.Id).SingleAsync();
    }

    /// <summary>Runs <paramref name="work"/> in a scope signed in as the records clerk, as the demo admin's scope is signed in.</summary>
    private static async Task AsClerkAsync(IServiceProvider sp, Func<IServiceProvider, Guid, Task> work)
    {
        var userMgr = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var clerk = await userMgr.FindByEmailAsync(Clerk.Email)
            ?? throw new InvalidOperationException("The demo records clerk is missing.");
        await using var scope = sp.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        await DemoSeederSignIn.SignInAsync(scope.ServiceProvider, clerk);
        await work(scope.ServiceProvider, Guid.Parse(clerk.Id));
    }
}

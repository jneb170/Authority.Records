using MediatR;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Release;
using Modules.Records.Application.Release.Copies;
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
/// break-in report, with no copy yet.</item>
/// </list>
/// Runs once per agency: skipped while the agency has any request. Each piece is found before it is made, so a start that
/// failed part way (the module switched off, say) is finished by a later one.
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
            if (await db.ReleaseRequests.IgnoreQueryFilters().AnyAsync(r => r.AgencyId == agencyId))
                return;
            await GrantSupervisorAsync(sp, db, jurisdictionId, agencyId);
            var (incidentId, victimInvolvementId) = await EnsureStalkingReportAsync(sp, db, jurisdictionId, agencyId);
            await EnsurePseudonymAsync(sp, db, victimInvolvementId);
            await AsClerkAsync(sp, (clerkSp, clerkId) => SeedRequestsAsync(clerkSp, db, agencyId, clerkId, incidentId, logger));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not add the records release requests.");
        }
    }

    /// <summary>
    /// Gives the demo agency's Supervisor role the permissions to prepare and issue (D23 makes them restricted access, so no
    /// role holds them unless an agency adds them). Written to the role's row directly, as an operator does with the runbook,
    /// because the demo admin does not hold them and so may not add them (D37); the row's change is audited all the same.
    /// </summary>
    private static async Task GrantSupervisorAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId)
    {
        var defaults = RolePermissions.For(RoleNames.Supervisor).ToArray();
        var row = await db.AgencyRoles.FirstOrDefaultAsync(r => r.AgencyId == agencyId && r.RoleName == RoleNames.Supervisor);
        var current = row?.EffectivePermissions(defaults) ?? defaults.ToHashSet(StringComparer.Ordinal);
        if (SupervisorGains.All(current.Contains))
            return;
        if (row is null)
        {
            row = AgencyRole.Create(jurisdictionId, agencyId, RoleNames.Supervisor);
            db.AgencyRoles.Add(row);
        }
        row.SetPermissions([.. current, .. SupervisorGains], defaults);
        await db.SaveChangesAsync();
        sp.GetRequiredService<IAgencyRolePermissions>().Invalidate(agencyId);
    }

    /// <summary>The stalking report, its victim and the former partner she names, approved; made once, found after.</summary>
    private static async Task<(Guid IncidentId, Guid VictimInvolvementId)> EnsureStalkingReportAsync(
        IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId)
    {
        var sender = sp.GetRequiredService<ISender>();
        var incidentId = await db.Incidents.AsNoTracking()
            .Where(i => i.AgencyId == agencyId && i.CFSNum == StalkingCfs)
            .Select(i => (Guid?)i.Id)
            .FirstOrDefaultAsync();

        if (incidentId is null)
        {
            var victim = await NameAsync(sender, db, jurisdictionId, agencyId, "Venn", "Marisol", "Ines", "F", new DateTime(1990, 4, 17), "972-555-0188");
            var partner = await NameAsync(sender, db, jurisdictionId, agencyId, "Tolliver", "Garrick", "Dean", "M", new DateTime(1986, 9, 2), null);

            var details = new IncidentDetails
            {
                IncidentNum = string.Empty, // the agency's next number
                LocalNum = string.Empty,
                Description = "Stalking: Marisol Venn reports that a former partner has repeatedly followed her and waited near her bus stop.",
                CFSNum = StalkingCfs,
            };
            var recordNumber = await sender.Send(new CreateIncidentCommand(details));
            var created = await db.Incidents.AsNoTracking().Where(i => i.RecordNumber == recordNumber && i.AgencyId == agencyId)
                .Select(i => new { i.Id, i.IncidentNum }).SingleAsync();
            incidentId = created.Id;

            // An intersection already in the dataset: nobody's home, so no protected person's address.
            var locationId = await db.Locations.AsNoTracking()
                .Where(l => l.JurisdictionId == jurisdictionId && l.StreetAddress == "14th St & H Ave")
                .Select(l => (Guid?)l.Id).FirstOrDefaultAsync();
            var stalking = await db.Charges.AsNoTracking()
                .Where(c => c.OffenseName.ToLower() == "stalking")
                .OrderByDescending(c => c.DpsListVersion != null)
                .Select(c => (Guid?)c.Id).FirstOrDefaultAsync();
            await sender.Send(new SaveIncidentPageCommand(
                created.Id, details with { IncidentNum = created.IncidentNum },
                LocationId: locationId,
                // An evening nine days ago, on the agency's clock.
                OccurredOn: TimeZoneInfo.ConvertTimeToUtc(Today().AddDays(-9).ToDateTime(new TimeOnly(18, 40)), Zone),
                ChargeIdsToAdd: stalking is { } chargeId ? [chargeId] : null));

            await sender.Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, created.Id, "Initial report",
                "I (Ofc. M. Chen #231) met the complainant, Marisol Venn, who reports that her former partner, Garrick Tolliver, has " +
                "followed her from work to the bus stop at 14th St and H Ave on at least four evenings since the 20th, and has sent " +
                "messages saying he is watching her. She is afraid for her safety. She can be reached at 972-555-0188.\n\n" +
                "She was given the crime victim information and chose a pseudonym on the form provided. Screenshots of the messages " +
                "were collected. The report is forwarded to investigations for follow-up."));

            await sender.Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, created.Id, victim,
                await RoleAsync(db, agencyId, "Victim")));
            await sender.Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, created.Id, partner,
                await RoleAsync(db, agencyId, "Suspect")));
            await sender.Send(new SubmitIncidentForReviewCommand(created.Id, ApproveNow: true));
        }

        var victimRole = await RoleAsync(db, agencyId, "Victim");
        var involvementId = await db.NameInvolvements.AsNoTracking()
            .Where(i => i.OwnerType == InvolvementOwnerTypes.Incident && i.OwnerId == incidentId && i.RoleId == victimRole && i.UnlinkedAtUtc == null)
            .Select(i => i.Id).FirstAsync();
        return (incidentId.Value, involvementId);
    }

    /// <summary>The victim's pseudonym (subch. D brings two duties): the copy of the form given to her, the prosecutor's notice outstanding.</summary>
    private static async Task EnsurePseudonymAsync(IServiceProvider sp, AppDbContext db, Guid victimInvolvementId)
    {
        if (await db.VictimPseudonyms.AsNoTracking().AnyAsync(p => p.InvolvementId == victimInvolvementId && p.WithdrawnAtUtc == null))
            return;
        var sender = sp.GetRequiredService<ISender>();
        var formReceivedOn = Today().AddDays(-8);
        var id = await sender.Send(new RecordVictimPseudonymCommand(
            victimInvolvementId, Pseudonym, VictimPseudonyms.StalkingRecordingIndecentAssault, null, formReceivedOn));
        await sender.Send(new RecordPseudonymDutyCommand(id, null, VictimPseudonyms.VictimGivenCopy, formReceivedOn,
            "Given to the victim when she completed the form."));
    }

    /// <summary>The two requests, as the clerk logs and works them, and the basic information copy she decides.</summary>
    private static async Task SeedRequestsAsync(
        IServiceProvider sp, AppDbContext db, Guid agencyId, Guid clerkId, Guid stalkingId, ILogger logger)
    {
        var sender = sp.GetRequiredService<ISender>();
        var settings = await ReleaseSettings.ReadAsync(db, agencyId, CancellationToken.None);

        // A news outlet's request for the basic information about the stalking report: due in two business days.
        var media = await sender.Send(new LogReleaseRequestCommand(
            "Avery Quill", "Demo County Courier", "newsdesk@example.com", ReleaseRequests.Media, ReleaseRequests.Email,
            "Basic information about the stalking reported near 14th St and H Ave last week.",
            ReceivedAt(settings, businessDaysAgo: 8), null, [stalkingId], null));
        await AssignAsync(sender, db, media.Id, clerkId);

        // An insurer's request for the car break-in report: due tomorrow, nothing prepared yet.
        var carBreakIn = await db.Incidents.AsNoTracking()
            .Where(i => i.AgencyId == agencyId && i.IncidentNum == CarBreakInNumber)
            .Select(i => (Guid?)i.Id).FirstOrDefaultAsync();
        var insurer = await sender.Send(new LogReleaseRequestCommand(
            "Rowan Pike", "Example Mutual Insurance", "claims@example.com", ReleaseRequests.Insurer, ReleaseRequests.Portal,
            "The police report of the theft from our insured's vehicle at an apartment lot on E 15th St, for a claim.",
            ReceivedAt(settings, businessDaysAgo: 9), null, carBreakIn is { } id ? [id] : null, null));
        await AssignAsync(sender, db, insurer.Id, clerkId);

        // The clerk prepares the basic information copy and decides every item, so a visitor (not its preparer) can issue it.
        var copyId = await sender.Send(new CreateReleaseCopyCommand(media.Id, stalkingId, ReleaseCopies.BasicInformation));
        var copy = await sender.Send(new GetReleaseCopyQuery(copyId))
            ?? throw new InvalidOperationException("The seeded copy could not be read back.");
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
        logger.LogInformation("Demo dataset: seeded records requests {Media} and {Insurer}, and a copy ready to issue.", media.Number, insurer.Number);
    }

    private static async Task AssignAsync(ISender sender, AppDbContext db, Guid requestId, Guid userId)
    {
        var version = await db.ReleaseRequests.AsNoTracking().Where(r => r.Id == requestId).Select(r => r.ContentVersion).SingleAsync();
        await sender.Send(new AssignReleaseRequestCommand(requestId, version, userId));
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

    private static async Task<Guid> RoleAsync(AppDbContext db, Guid agencyId, string value) =>
        await db.PicklistItems.AsNoTracking()
            .Where(p => p.PicklistType == PicklistTypes.NameInvolvementRole && p.Value == value && p.IsActive && p.AgencyId == agencyId)
            .Select(p => p.Id).FirstAsync();

    private static async Task<Guid> NameAsync(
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
        var principal = await scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(clerk);
        if (scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>() is not IHostEnvironmentAuthenticationStateProvider hostAuth)
            throw new InvalidOperationException("The authentication state provider does not accept a host-set user.");
        hostAuth.SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));
        await work(scope.ServiceProvider, Guid.Parse(clerk.Id));
    }
}

using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Cases.Commands.AssignCase;
using Modules.Records.Application.Cases.Commands.ChangeCaseStatus;
using Modules.Records.Application.Cases.Commands.CloseCase;
using Modules.Records.Application.Cases.Commands.OpenCase;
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

    private sealed record Story(
        string IncidentNum,
        Who? AssignTo,
        string? UnitValue,
        string? AssignNote,
        CaseStatus? Status,
        string? StatusNote,
        string? SuspendCode,
        string? CloseCode,
        string? Explanation);

    /// <summary>
    /// What happened to each seeded incident's case. Shoplift and harassment are left in the
    /// unassigned queue on purpose, so a visitor (a supervisor) has something to assign.
    /// </summary>
    private static readonly Story[] Stories =
    [
        new("26-004512", Who.Property, "PropertyCrimes", "Pry-tool burglaries are on the property crimes rotation.",
            CaseStatus.PendingProsecution, "Carter arrested on the warrant; case filed with the DA for a charging decision.",
            null, null, null),
        new("26-004588", Who.Persons, "CrimesAgainstPersons", "Armed robbery with an on-view arrest; follow-up on the second suspect.",
            CaseStatus.PendingLab, "Store video and the recovered knife sent to the lab.",
            null, null, null),
        new("26-004421", Who.Property, "PropertyCrimes", null,
            null, null,
            CaseDispositions.SuspectUnidentified,
            null,
            "No suspect description and no video. Canvass of the block negative. Victim told by phone the case is suspended and will be reopened if anything new comes in."),
        new("26-004530", Who.Persons, "CrimesAgainstPersons", null,
            null, null, null,
            CaseDispositions.ClearedByArrest,
            "Doyle arrested on probable cause the night of the assault; victim statement and bartender's account in the file."),
        new("26-004102", null, null, null, null, null, null,
            CaseDispositions.ClearedByArrest,
            "On-view possession arrest by patrol; no follow-up needed."),
        new("26-004377", null, null, null, null, null, null,
            CaseDispositions.ClosedAtIntake,
            "Minor collision, crash report filed, no criminal offense. Not assigned for follow-up."),
        new("26-004298", null, null, null, null, null, null,
            CaseDispositions.NonCriminal,
            "Welfare check; resident safe, referred to adult protective services."),
        // Left waiting for a supervisor; only their opening time is moved back.
        new("26-004571", null, null, null, null, null, null, null, null),
        new("26-004466", null, null, null, null, null, null, null, null),
    ];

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

        await sender.Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.InvestigativeUnit));
        var units = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.InvestigativeUnit)
            .ToDictionaryAsync(p => p.Value, p => p.Id);

        var scripted = 0;
        foreach (var story in Stories)
        {
            var incident = await db.Incidents.AsNoTracking()
                .Where(i => i.AgencyId == agencyId && i.IncidentNum == story.IncidentNum)
                .Select(i => new { i.Id, i.CreatedAt })
                .FirstOrDefaultAsync();
            if (incident is null)
                continue;

            var caseRecord = await db.Cases.AsNoTracking().FirstOrDefaultAsync(c => c.IncidentId == incident.Id);
            if (caseRecord is null || caseRecord.Status != CaseStatus.Unassigned ||
                caseRecord.StatusChanges.Count != 1 || caseRecord.Assignments.Count != 0)
                continue;

            try
            {
                var played = await PlayAsync(sender, caseRecord.Id, story, detectives, units);
                var moved = await SpreadHistoryAsync(db, caseRecord.Id, incident.CreatedAt);
                if (played || moved)
                    scripted++;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not script the case on incident {IncidentNum}.", story.IncidentNum);
            }
        }

        if (withoutCase.Count > 0 || scripted > 0)
        {
            await sender.Send(new RebuildReadModelsCommand());
            logger.LogInformation("Demo dataset: opened {Opened} case(s) and scripted {Scripted}.", withoutCase.Count, scripted);
        }
    }

    private static async Task<bool> PlayAsync(
        ISender sender, Guid caseId, Story story, IReadOnlyDictionary<Who, Guid> detectives, IReadOnlyDictionary<string, Guid> units)
    {
        var played = false;
        if (story.AssignTo is { } who && detectives.TryGetValue(who, out var detective))
        {
            Guid? unit = story.UnitValue is not null && units.TryGetValue(story.UnitValue, out var u) ? u : null;
            await sender.Send(new AssignCaseCommand(caseId, detective, unit, story.AssignNote));
            played = true;
        }

        if (story.Status is { } status)
        {
            await sender.Send(new ChangeCaseStatusCommand(caseId, status, story.StatusNote));
            played = true;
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
    /// The commands stamp everything "now". Move the case's opening to two hours after the report
    /// was written and space each later step a day or so apart (never into the future), keeping
    /// the order, so ages and the timeline read like a real case.
    /// </summary>
    private static async Task<bool> SpreadHistoryAsync(AppDbContext db, Guid caseId, DateTime incidentCreatedAt)
    {
        var caseRecord = await db.Cases.SingleAsync(c => c.Id == caseId);
        var now = DateTime.UtcNow;
        var opened = incidentCreatedAt.AddHours(2);
        if (opened > now) opened = now;
        if (caseRecord.OpenedAtUtc == opened)
            return false; // already spread on an earlier start

        // Rows written by one command share a timestamp; keep them together.
        var steps = caseRecord.StatusChanges.Select(s => (s.OnUtc, Entry: (object)s))
            .Concat(caseRecord.Assignments.Select(a => (a.OnUtc, Entry: (object)a)))
            .GroupBy(x => x.OnUtc)
            .OrderBy(g => g.Key)
            .ToList();

        var span = now - opened;
        var gap = steps.Count <= 1 ? TimeSpan.Zero : TimeSpan.FromTicks(Math.Min(TimeSpan.FromDays(1.5).Ticks, span.Ticks / steps.Count));

        DateTime? assignedAt = null;
        var statusAt = opened;
        for (var i = 0; i < steps.Count; i++)
        {
            var when = opened + gap * i;
            foreach (var (_, entry) in steps[i])
            {
                db.Entry(entry).Property(nameof(CaseStatusChange.OnUtc)).CurrentValue = when;
                if (entry is CaseAssignment a && a.ToUserId is not null) assignedAt = when;
                if (entry is CaseStatusChange) statusAt = when;
            }
        }

        var entryCase = db.Entry(caseRecord);
        entryCase.Property(nameof(Case.OpenedAtUtc)).CurrentValue = opened;
        entryCase.Property(nameof(Case.StatusChangedAtUtc)).CurrentValue = statusAt;
        if (caseRecord.AssignedAtUtc is not null && assignedAt is not null)
            entryCase.Property(nameof(Case.AssignedAtUtc)).CurrentValue = assignedAt;
        if (caseRecord.ClosedAtUtc is not null)
            entryCase.Property(nameof(Case.ClosedAtUtc)).CurrentValue = statusAt;

        await db.SaveChangesAsync();
        return true;
    }
}

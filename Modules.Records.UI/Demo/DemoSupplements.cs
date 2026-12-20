using MediatR;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Incidents.Review.Supplements;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The demo's supplement written from the incident (post-MVP item 3, PR 2; <c>Documents/specs/supplements-from-the-incident.md</c>):
/// Ofc. J. Ramirez #214, an assisting officer on the closed taproom report (26-004530) and the officer who arrested Doyle,
/// adds his part to Ofc. Chen's report as a backup officer does once a report is approved and closed, with no case needed,
/// and submits it for review. A visitor finds it on the closed report and its print, waiting for review, and in "Supplements
/// awaiting my review" on the home page to approve or return. It is written in a scope of its own as the officer, through the
/// commands the incident screen sends, so the agency's SupplementWriting rule admits him as a named officer and the
/// supplement is his.
/// </summary>
internal static class DemoSupplements
{
    /// <summary>The closed report the supplement is written on: the fight at The Fillmore Pub.</summary>
    internal const string ReportNumber = "26-004530";

    internal const string Title = "Assisting officer's statement";

    internal const string Text =
        "I (Ofc. J. Ramirez #214) arrived as the second unit, behind Ofc. M. Chen #231. Bar staff had separated the two men; " +
        "Kevin Doyle was standing by the front door with two employees. I stayed with Doyle while Ofc. Chen spoke with Tyler Simmons and the witnesses.\n\n" +
        "Doyle told me Simmons had insulted him and shoved him at the bar, and that he hit him once in return. I saw no injury on Doyle. " +
        "When Ofc. Chen confirmed the witnesses' account, I arrested Doyle for assault causing bodily injury, handcuffed him (checked for fit and double-locked) " +
        "and searched him incident to arrest. Nothing was found. See linked arrest.\n\n" +
        "The bar manager told me the camera over the bar keeps its recordings for 30 days. I asked her to save a copy of the night's recording for investigations.";

    /// <summary>
    /// Writes the supplement once, on a database whose taproom report is there: a database not reset keeps the one it has,
    /// whatever a visitor did with it. A failure is logged and the rest of the seed goes on.
    /// </summary>
    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid agencyId, ILogger logger)
    {
        try
        {
            var incidentId = await db.Incidents.IgnoreQueryFilters().AsNoTracking()
                .Where(i => i.AgencyId == agencyId && i.IncidentNum == ReportNumber && !i.IsDeleted)
                .Select(i => (Guid?)i.Id)
                .FirstOrDefaultAsync();
            if (incidentId is not { } id)
                return;

            var officer = await sp.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(DemoOfficers.Ramirez.Email);
            if (officer is null)
            {
                logger.LogWarning("Demo dataset: Ofc. Ramirez's account is missing, so the taproom report has no backup officer's supplement.");
                return;
            }
            var officerId = Guid.Parse(officer.Id);
            if (await WrittenAsync(db, id, officerId) is not null)
                return;
            // Named on the report as its assisting officer is what lets him write it. A database seeded before the officers of
            // record were (and not reset since) does not name him: it gets the supplement at its next reset, not a warning at
            // every start.
            if (!await db.OfficersOfRecord.IgnoreQueryFilters().AsNoTracking()
                    .AnyAsync(o => o.UserId == officerId && o.OwnerType == RestrictableRecordTypes.Incident && o.OwnerId == id))
            {
                logger.LogInformation("Demo dataset: Ofc. Ramirez is not named on the taproom report, so it gets his supplement at the next reset.");
                return;
            }

            await using var scope = sp.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            var principal = await scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(officer);
            if (scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>() is not IHostEnvironmentAuthenticationStateProvider hostAuth)
                throw new InvalidOperationException("The authentication state provider does not accept a host-set user.");
            hostAuth.SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();

            await sender.Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, id, Title, Text, AsSupplement: true));
            // Submitted where the agency reviews supplements (the demo keeps the default); otherwise it needs no review.
            if (await WrittenAsync(db, id, officerId) is { ReviewStatus: ReviewStatuses.NotSubmitted } written)
                await sender.Send(new SubmitSupplementForReviewCommand(id, written.NarrativeId));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not write the backup officer's supplement on the taproom report.");
        }
    }

    /// <summary>
    /// The officer's supplement on the report, deleted or not, with its review state; null if he never wrote one. Found by its
    /// writer, whom nobody else can be, not its title, which a visitor working the case may change.
    /// </summary>
    private static async Task<(Guid NarrativeId, string ReviewStatus)?> WrittenAsync(AppDbContext db, Guid incidentId, Guid officerId)
    {
        var found = await db.NarrativeLinks.IgnoreQueryFilters().AsNoTracking()
            .Where(l => l.OwnerType == NarrativeOwnerTypes.Incident && l.OwnerId == incidentId && l.IsSupplement && l.LinkedByUserId == officerId)
            .Select(l => new { l.NarrativeId, l.ReviewStatus })
            .FirstOrDefaultAsync();
        return found is null ? null : (found.NarrativeId, found.ReviewStatus);
    }
}

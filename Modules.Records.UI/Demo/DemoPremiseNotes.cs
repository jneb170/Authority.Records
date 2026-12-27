using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Locations.PremiseNotes;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The demo agency's hazard notes (roadmap 1.12 PR 7, spec "How the demo keeps working"): a dog in one of the made-up apartments, and the gate
/// of the storage yard, written thirteen months ago and three weeks past its review, so the demo shows a note that is due. Written with the command a user's
/// entry sends. Runs once per jurisdiction: when any note is there nothing is added, so a visitor's changes are kept.
/// </summary>
internal static class DemoPremiseNotes
{
    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, ILogger logger)
    {
        try
        {
            if (await db.PremiseNotes.IgnoreQueryFilters().AnyAsync(n => n.JurisdictionId == jurisdictionId))
                return;

            var sender = sp.GetRequiredService<ISender>();
            // A database seeded before the notes has no list of their kinds yet (idempotent).
            await sender.Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.PremiseHazard));

            if (await PlaceAsync(db, jurisdictionId, "Alder Flats Apartments", "214") is { } apartment)
                await sender.Send(new WritePremiseNoteCommand(apartment, "Dog",
                    "Large dog, loose in the apartment. It goes for the door when somebody knocks: ask for it to be shut away first.", PremiseNoteSources.Officer));

            if (await PlaceAsync(db, jurisdictionId, "Juniper Gate Storage", null) is { } yard)
            {
                var id = await sender.Send(new WritePremiseNoteCommand(yard, "AccessCode",
                    "The Harrow Ave gate locks at 9 PM. The manager gave dispatch the officers' code: ask for it on the radio.", PremiseNoteSources.Owner));
                var note = await db.PremiseNotes.IgnoreQueryFilters().SingleAsync(n => n.Id == id);
                var written = DateTime.UtcNow.AddDays(-21).AddMonths(-ConfigurationKeys.DefaultPremiseNoteReviewMonths);
                db.Entry(note).Property(nameof(PremiseNote.WrittenAtUtc)).CurrentValue = written;
                db.Entry(note).Property(nameof(PremiseNote.ReviewOn)).CurrentValue =
                    DateOnly.FromDateTime(written).AddMonths(ConfigurationKeys.DefaultPremiseNoteReviewMonths);
                await db.SaveChangesAsync();
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not add the hazard notes.");
        }
    }

    private static Task<Guid?> PlaceAsync(AppDbContext db, Guid jurisdictionId, string placeName, string? apartment)
    {
        var names = DemoPlaces.NamesOf(placeName);
        return db.Locations.AsNoTracking()
            .Where(l => l.JurisdictionId == jurisdictionId && names.Contains(l.CommonPlaceName!) && l.AptSuite == apartment)
            .OrderBy(l => l.RecordNumber)
            .Select(l => (Guid?)l.Id)
            .FirstOrDefaultAsync();
    }
}

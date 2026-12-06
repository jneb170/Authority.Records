using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The demo agency's narrative templates (roadmap 2.4): three plain examples. Each is headings and prompts the writer
/// replaces, never a fact of a record, and none names a state. Added once: an agency that has any template, switched off
/// or not, is left as its administrators shaped it, so the seeder never brings back one they removed from use.
/// </summary>
internal static class DemoNarrativeTemplates
{
    public static async Task EnsureSafelyAsync(AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        try
        {
            if (await db.NarrativeTemplates.IgnoreQueryFilters().AnyAsync(t => t.AgencyId == agencyId))
                return;

            db.NarrativeTemplates.AddRange(
                NarrativeTemplate.Create(jurisdictionId, agencyId, "General incident report", [],
                    "Summary of the call:\n[who called, when, and what was reported]\n\n"
                    + "Arrival and observations:\n[what you saw and heard on arrival]\n\n"
                    + "Actions taken:\n[what you did, and who else was involved]\n\n"
                    + "Disposition:\n[how the call ended]"),
                NarrativeTemplate.Create(jurisdictionId, agencyId, "Burglary", ["220"],
                    "Point and method of entry:\n[where and how entry was made]\n\n"
                    + "Scene and evidence:\n[condition of the scene; evidence collected and by whom]\n\n"
                    + "Property taken or damaged:\n[describe; see the property section for details]\n\n"
                    + "Witnesses and canvass:\n[who was spoken to, and what they said]\n\n"
                    + "Suspect information:\n[description, vehicle, direction of travel, or none known]"),
                NarrativeTemplate.Create(jurisdictionId, agencyId, "Assault", ["13A", "13B"],
                    "Complainant's account:\n[what the complainant says happened]\n\n"
                    + "Injuries and medical response:\n[injuries seen, treatment offered or refused]\n\n"
                    + "Suspect's account:\n[what the suspect says, or why none was taken]\n\n"
                    + "Witnesses:\n[who saw or heard what]\n\n"
                    + "Evidence and photographs:\n[what was collected or photographed]"));
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not add the seeded narrative templates.");
        }
    }
}

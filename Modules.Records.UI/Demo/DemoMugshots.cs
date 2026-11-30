using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Photos for a few demo names, so the name page's photo card (React and classic) shows what a person with photos looks
/// like. The images are generated placeholders (a flat silhouette, the person's initials and a "DEMO - NOT A PHOTO" band;
/// <c>scripts/demo-assets/generate-demo-mugshots.py</c> makes them), never photographs of anyone, and are embedded in
/// the app.
/// <para>
/// They go in through the application's own upload command, so storage, the database rows and the read models are as
/// for a user's upload. Runs on every start and is idempotent: a name that has any photo already (the seed's own or a
/// visitor's) is left alone, and a name that is not there, or is being edited, is skipped and tried on the next start.
/// A manual deploy keeps the demo's data and uploads, and the nightly reset reseeds both, so this works for either.
/// </para>
/// </summary>
internal static class DemoMugshots
{
    private sealed record Photo(string Resource, string FileName, int DaysAgo, bool Primary);

    private sealed record Script(string Last, string First, Photo[] Photos);

    private static readonly Script[] Scripts =
    [
        new("Carter", "Marcus",
        [
            new("carter-front", "carter-front.png", 3, Primary: true),
            new("carter-side", "carter-side.png", 3, Primary: false),
        ]),
        new("Reyes", "Anthony", [new("reyes", "reyes.png", 9, Primary: true)]),
        new("Doyle", "Kevin", [new("doyle", "doyle.png", 2, Primary: true)]),
        new("Simmons", "Tyler", [new("simmons", "simmons.png", 14, Primary: true)]),
        new("Foster", "Jessica", [new("foster", "foster.png", 21, Primary: true)]),
    ];

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, ILogger logger)
    {
        foreach (var script in Scripts)
        {
            try
            {
                await ApplyAsync(sp, db, jurisdictionId, script, logger);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not add the photos of {Last}, {First}.", script.Last, script.First);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private static async Task ApplyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Script script, ILogger logger)
    {
        var nameId = await db.Names
            .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null
                        && (n.LastOrBusinessName == script.Last || n.LastOrBusinessName == script.Last.ToUpper())
                        && (n.FirstName == script.First || n.FirstName == script.First.ToUpper()))
            .OrderBy(n => n.RecordNumber) // the seeded person, not a visitor's later namesake
            .Select(n => (Guid?)n.Id)
            .FirstOrDefaultAsync();
        if (nameId is null)
            return;

        // Any photo, even a visitor's, means the name is no longer the seed's to change.
        if (await db.MugshotLinks.AnyAsync(l => l.OwnerType == MugshotOwnerTypes.Name && l.OwnerId == nameId))
            return;

        var sender = sp.GetRequiredService<ISender>();
        foreach (var photo in script.Photos)
        {
            var content = ReadResource(photo.Resource);
            await sender.Send(new UploadMugshotCommand(
                MugshotOwnerTypes.Name, nameId.Value, photo.FileName, "image/png", content, photo.Primary,
                DateTime.UtcNow.AddDays(-photo.DaysAgo)));
        }

        logger.LogInformation("Demo dataset: added {Count} placeholder photo(s) to {Last}, {First}.", script.Photos.Length, script.Last, script.First);
    }

    private static byte[] ReadResource(string name)
    {
        var assembly = typeof(DemoMugshots).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(r => r.EndsWith($".Demo.Mugshots.{name}.png", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}

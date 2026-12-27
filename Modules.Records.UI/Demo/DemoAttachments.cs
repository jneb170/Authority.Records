using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Files on a few seeded reports (roadmap 1.8 PR 8b, <c>Documents/specs/1.8-attachments.md</c>, "How the demo keeps working"),
/// so the attachments section shows what a report with files looks like: a scene drawing on the Cottonbell Pharmacy burglary
/// (<c>26-004512</c>, record 10000) and one on the Lantern Hill Park graffiti waiting for review (<c>26-004590</c>), and a signed
/// consent to search the complainant's phone on the harassment case (<c>26-004466</c>). Each is a generated placeholder, a
/// flat drawing or a made-up form stamped "DEMO - NOT A REAL DOCUMENT" (<c>scripts/demo-assets/generate-demo-attachments.py</c>
/// makes them), never a photograph or a real document, and is embedded in the app.
/// <para>
/// They go in through the application's own command (<see cref="AddAttachmentCommand"/>), buffered as an upload is, so the
/// file checks, the store, the rows, the audit and the record's rules are as for a user's upload; the demo has no scanner, so
/// each says "Not scanned" (the owner's answer to the spec's question 12). A report takes a file only while it is a draft or
/// open and neither waiting for review nor approved (D6, 1.1's freeze, A3), so on a fresh database the reports' files go in
/// before the reports are approved or submitted (<see cref="DemoDataset"/> calls this before <c>FinishAsync</c>), and the
/// case's once the cases are opened (a second call, after them). A database seeded before this step gets the case's file at
/// its next start, and the reports' only after the nightly reset: an approved report's files change only in an amendment,
/// and the seeding never makes one.
/// </para>
/// <para>
/// Each file is dated when its story adds it (the row's added time, stamped after the command saves it, as the dataset dates
/// its reports): a report's before the report was approved, the case's after the case was opened.
/// </para>
/// <para>
/// Runs on every start and is idempotent: a record that has any file, even a removed one or a visitor's, is no longer the
/// seed's to change, and is left alone; a record that is not there, not in a state that takes a file, or whose upload fails
/// is skipped and tried on the next start.
/// </para>
/// </summary>
internal static class DemoAttachments
{
    /// <summary>
    /// A file to attach to a seeded incident (by its number) or to that incident's case. <paramref name="TakenAfterReport"/>
    /// places when the photograph was taken or the paper signed, and <paramref name="AddedAfterReport"/> when the file was
    /// added, both after the report was made: a report's file before the report was approved or submitted (half an hour
    /// after it was written, <c>DemoDataset.BackdateRecordsAsync</c>), the case's once the case was opened (two hours after).
    /// </summary>
    internal sealed record Script(
        string OwnerType, string IncidentNumber, string FileName, string TypeCode, string Title, string Description,
        TimeSpan TakenAfterReport, TimeSpan AddedAfterReport);

    internal static readonly Script[] Scripts =
    [
        new(AttachmentOwnerTypes.Incident, "26-004512", "scene-rear-door.png", "ScenePhotograph",
            "Rear service door, pry marks",
            "The forced rear service door at Cottonbell Pharmacy: pry marks on the frame beside the latch, with a scale and marker 1.",
            TimeSpan.FromMinutes(25), TimeSpan.FromMinutes(50)),
        new(AttachmentOwnerTypes.Incident, "26-004590", "scene-restroom-wall.png", "ScenePhotograph",
            "Restroom building, north wall",
            "Black and silver spray paint on the north wall of the restroom building at Lantern Hill Park, with a scale and marker 1.",
            TimeSpan.FromMinutes(20), TimeSpan.FromMinutes(45)),
        new(AttachmentOwnerTypes.Case, "26-004466", "consent-to-search-phone.pdf", "ConsentForm",
            "Consent to search the complainant's phone",
            "The complainant's signed consent to copy the reported messages, call log entries and screenshots from their phone.",
            TimeSpan.FromMinutes(45), TimeSpan.FromHours(3)),
    ];

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        foreach (var script in Scripts)
        {
            try
            {
                await ApplyAsync(sp, db, jurisdictionId, agencyId, script, logger);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Demo dataset: could not attach {File} to the {Owner} of incident {Number}.",
                    script.FileName, script.OwnerType.ToLowerInvariant(), script.IncidentNumber);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private static async Task ApplyAsync(
        IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, Script script, ILogger logger)
    {
        var incident = await db.Incidents.AsNoTracking()
            .Where(i => i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId && i.IncidentNum == script.IncidentNumber)
            .OrderBy(i => i.RecordNumber) // the seeded report
            .Select(i => new { i.Id, i.Status, i.ReviewStatus, i.OccurredOn, i.ReportedOnUtc })
            .FirstOrDefaultAsync();
        if (incident is null)
            return;

        Guid ownerId;
        if (script.OwnerType == AttachmentOwnerTypes.Incident)
        {
            // What the report takes a file in: anything else is refused, and the seeding makes no amendment.
            if (incident.Status is not (RecordStatus.Draft or RecordStatus.Open)
                || incident.ReviewStatus is not (ReviewStatuses.NotSubmitted or ReviewStatuses.Returned))
                return;
            ownerId = incident.Id;
        }
        else
        {
            var caseId = await db.Cases.AsNoTracking()
                .Where(c => c.IncidentId == incident.Id)
                .Select(c => (Guid?)c.Id)
                .FirstOrDefaultAsync();
            if (caseId is null)
                return;
            ownerId = caseId.Value;
        }

        // Any file, even one removed or a visitor's, means the record is no longer the seed's to change.
        if (await db.Attachments.IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .AnyAsync(a => a.OwnerType == script.OwnerType && a.OwnerId == ownerId))
            return;

        var reported = incident.ReportedOnUtc ?? incident.OccurredOn;
        DateTime? takenAt = reported is { } r ? Earliest(r + script.TakenAfterReport) : null;
        var content = ReadResource(script.FileName);
        await using var upload = await sp.GetRequiredService<IAttachmentUploadBuffer>()
                                     .TryBufferAsync(new MemoryStream(content, writable: false), script.FileName, content.Length, CancellationToken.None)
                                 ?? throw new InvalidOperationException($"The demo file {script.FileName} could not be buffered.");
        var added = await sp.GetRequiredService<ISender>().Send(new AddAttachmentCommand(
            script.OwnerType, ownerId, upload, script.TypeCode, script.Title, script.Description, takenAt));

        // Dated when the story adds it, as the dataset dates its reports (issue #99), so a report approved days ago does not
        // show a file added today, after its approval, which its freeze would have refused.
        if (reported is { } at)
        {
            var addedAt = Earliest(at + script.AddedAfterReport);
            await db.Attachments.IgnoreQueryFilters()
                .Where(a => a.Id == added.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(a => a.CreatedAt, addedAt).SetProperty(a => a.ModifiedAt, addedAt));
        }

        logger.LogInformation("Demo dataset: attached {File} to the {Owner} of incident {Number}.",
            script.FileName, script.OwnerType.ToLowerInvariant(), script.IncidentNumber);
    }

    /// <summary>Never a time in the future, which the command refuses (a report made minutes before the seeding).</summary>
    private static DateTime Earliest(DateTime value)
    {
        var now = DateTime.UtcNow.AddMinutes(-1);
        return value < now ? value : now;
    }

    internal static byte[] ReadResource(string fileName)
    {
        var assembly = typeof(DemoAttachments).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(r => r.EndsWith($".Demo.Attachments.{fileName}", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}

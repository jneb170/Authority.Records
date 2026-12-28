using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Demo;
using Shared.Infrastructure.Persistence;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Demo;

/// <summary>
/// The demo's seeded files (roadmap 1.8 PR 8b, <see cref="DemoAttachments"/>) through the real host: a fresh database gets a
/// scene drawing on the burglary and on the graffiti report waiting for review, and the consent form on the harassment case, each
/// through the application's command (stored, its hash recorded, "Not scanned", typed from the agency's list) and served to a
/// visitor as any file is; a second start adds nothing; a database whose files are gone gets the case's back at its next start,
/// but never the approved or waiting reports' (their freeze); and a record with a removed file is left alone. Its own seeded host,
/// as the test removes files.
/// </summary>
public sealed class DemoAttachmentsTests(DemoDatasetSeedTests.SeededHost host) : IClassFixture<DemoDatasetSeedTests.SeededHost>
{
    [Fact]
    public async Task The_files_pass_the_upload_checks_as_an_image_and_a_pdf()
    {
        foreach (var script in DemoAttachments.Scripts)
        {
            var check = await RecordFileTypes.CheckAsync(new MemoryStream(DemoAttachments.ReadResource(script.FileName)),
                AttachmentSettingValues.DefaultFileKinds, CancellationToken.None);
            Assert.True(check.IsAccepted, $"{script.FileName}: {check.Refusal}");
            Assert.Equal(script.FileName.EndsWith(".pdf", StringComparison.Ordinal) ? RecordFileKinds.Pdf : RecordFileKinds.Image, check.Kind);
        }
    }

    [Fact]
    public async Task The_seed_attaches_the_files_once_and_a_later_start_adds_only_what_a_record_may_still_take()
    {
        var agencyId = await AgencyAsync();

        // A fresh database: one file on each record, through the command, as a user's upload is stored.
        var files = await FilesAsync();
        Assert.Equal(
            [
                (AttachmentOwnerTypes.Case, "26-004466", "consent-to-search-phone.pdf"),
                (AttachmentOwnerTypes.Incident, "26-004512", "scene-rear-door.png"),
                (AttachmentOwnerTypes.Incident, "26-004590", "scene-restroom-wall.png"),
            ],
            files.Select(f => (f.OwnerType, f.Number, f.Attachment.OriginalFileName)).ToList());
        Assert.All(files, f =>
        {
            var script = DemoAttachments.Scripts.Single(s => s.FileName == f.Attachment.OriginalFileName);
            Assert.Equal(agencyId, f.Attachment.AgencyId);
            Assert.Equal(1, f.Attachment.Sequence);
            Assert.Equal(script.TypeCode, f.Attachment.TypeCode);
            Assert.Equal(script.Title, f.Attachment.Title);
            Assert.Equal(AttachmentScanStatuses.NotScanned, f.Attachment.ScanStatus);
            Assert.False(f.Attachment.IsDeleted);
            // Taken or signed the script's time after its report was made (all the seeded reports are days old).
            Assert.Equal(f.ReportedAtUtc + script.TakenAfterReport, f.Attachment.TakenAtUtc);
            // Added when the story adds it, not at the seeding: before the report's approval, after the case's opening.
            Assert.Equal(f.ReportedAtUtc + script.AddedAfterReport, f.Attachment.CreatedAt);
            Assert.Equal(DemoAttachments.ReadResource(script.FileName).Length, f.Attachment.SizeBytes);
        });
        Assert.Equal(
            [RecordFileKinds.Pdf, RecordFileKinds.Image, RecordFileKinds.Image],
            files.Select(f => f.Attachment.FileKind).ToList());
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("could not attach", StringComparison.Ordinal));

        // The reports were approved or submitted after their files went in, as the dataset tells them.
        var burglary = await IncidentAsync("26-004512");
        Assert.Equal((RecordStatus.Open, ReviewStatuses.Approved), (burglary.Status, burglary.ReviewStatus));
        var graffiti = await IncidentAsync("26-004590");
        Assert.Equal((RecordStatus.Draft, ReviewStatuses.Pending), (graffiti.Status, graffiti.ReviewStatus));
        // And their dates say so: the burglary's file was added before the report was approved, the case's after it opened.
        Assert.True(files.Single(f => f.Number == "26-004512").Attachment.CreatedAt < burglary.FirstOpenedAtUtc);
        var consent = files.Single(f => f.OwnerType == AttachmentOwnerTypes.Case).Attachment;
        var caseOpened = await InScopeAsync(db => db.Cases.IgnoreQueryFilters().Where(c => c.Id == consent.OwnerId).Select(c => c.OpenedAtUtc).SingleAsync());
        Assert.True(caseOpened < consent.CreatedAt);

        // A visitor sees the burglary's file and is shown the drawing, the bytes that were embedded.
        using var visitor = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Supervisor, agencyId, jurisdictionId: await JurisdictionAsync()));
        var listed = (await JsonAsync(await visitor.GetAsync($"/api/v1/incidents/{burglary.Id}/attachments"))).GetProperty("items").EnumerateArray().ToList();
        var listedId = Assert.Single(listed).GetProperty("id").GetGuid();
        var content = await visitor.GetAsync($"/api/v1/attachments/{listedId}/content");
        content.EnsureSuccessStatusCode();
        Assert.Equal("image/png", content.Content.Headers.ContentType?.MediaType);
        Assert.Equal(DemoAttachments.ReadResource("scene-rear-door.png"), await content.Content.ReadAsByteArrayAsync());

        // And the case's consent form, a PDF, downloaded as stored (no inline view for a PDF, D17).
        var caseFile = files.Single(f => f.OwnerType == AttachmentOwnerTypes.Case).Attachment;
        var listedOnCase = (await JsonAsync(await visitor.GetAsync($"/api/v1/cases/{caseFile.OwnerId}/attachments"))).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(caseFile.Id, Assert.Single(listedOnCase).GetProperty("id").GetGuid());
        var download = await visitor.PostAsync($"/api/v1/attachments/{caseFile.Id}/download");
        download.EnsureSuccessStatusCode();
        Assert.EndsWith(".pdf", download.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal(DemoAttachments.ReadResource("consent-to-search-phone.pdf"), await download.Content.ReadAsByteArrayAsync());

        // The next start finds them and adds nothing.
        var before = await IdsAsync();
        await StartAgainAsync();
        Assert.Equal(before, await IdsAsync());

        // A database whose files are gone (one seeded before this step; a manual deploy does not reset the demo) gets the
        // case's back at its next start. The reports are approved or waiting for review now, so theirs are never tried.
        await InScopeAsync(db => db.Attachments.IgnoreQueryFilters().ExecuteDeleteAsync());
        await StartAgainAsync();
        Assert.Equal(
            [(AttachmentOwnerTypes.Case, "26-004466", "consent-to-search-phone.pdf")],
            (await FilesAsync()).Select(f => (f.OwnerType, f.Number, f.Attachment.OriginalFileName)).ToList());
        Assert.DoesNotContain(host.Logs.Warnings, w => w.Contains("could not attach", StringComparison.Ordinal));

        // A record whose file someone removed is left alone: the removed file stays the only one.
        await InScopeAsync(db => db.Attachments.IgnoreQueryFilters().ExecuteUpdateAsync(u => u.SetProperty(a => a.IsDeleted, true)));
        await StartAgainAsync();
        var left = Assert.Single(await FilesAsync());
        Assert.True(left.Attachment.IsDeleted);
    }

    /// <summary>
    /// Every seeded file with the number of the incident whose record (the report or its case) it is on and when that report
    /// was made, ordered by owner type and number.
    /// </summary>
    private Task<List<(string OwnerType, string Number, DateTime? ReportedAtUtc, Attachment Attachment)>> FilesAsync() => InScopeAsync(async db =>
    {
        var attachments = await db.Attachments.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        var incidents = await db.Incidents.IgnoreQueryFilters().AsNoTracking()
            .Select(i => new { i.Id, i.IncidentNum, Reported = i.ReportedOnUtc ?? i.OccurredOn }).ToListAsync();
        var cases = await db.Cases.IgnoreQueryFilters().AsNoTracking().Select(c => new { c.Id, c.IncidentId }).ToListAsync();
        return attachments
            .Select(a =>
            {
                var incidentId = a.OwnerType == AttachmentOwnerTypes.Case ? cases.Single(c => c.Id == a.OwnerId).IncidentId : a.OwnerId;
                var incident = incidents.Single(i => i.Id == incidentId);
                return (a.OwnerType, incident.IncidentNum, incident.Reported, a);
            })
            .OrderBy(f => f.OwnerType, StringComparer.Ordinal).ThenBy(f => f.IncidentNum, StringComparer.Ordinal).ToList();
    });

    private Task<List<Guid>> IdsAsync() =>
        InScopeAsync(db => db.Attachments.IgnoreQueryFilters().Select(a => a.Id).OrderBy(i => i).ToListAsync());

    private Task<Incident> IncidentAsync(string number) =>
        InScopeAsync(db => db.Incidents.IgnoreQueryFilters().AsNoTracking().Where(i => i.IncidentNum == number).OrderBy(i => i.RecordNumber).FirstAsync());

    private async Task<Guid> AgencyAsync()
    {
        using var scope = host.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var jurisdictionId = await JurisdictionAsync();
        return await auth.Agencies.IgnoreQueryFilters()
            .Where(a => a.JurisdictionId == jurisdictionId && a.Code == DemoUserDefaults.AgencyCode).Select(a => a.Id).SingleAsync();
    }

    private async Task<Guid> JurisdictionAsync()
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Jurisdictions.IgnoreQueryFilters()
            .Where(j => j.Code == DemoUserDefaults.JurisdictionCode).Select(j => j.Id).SingleAsync();
    }

    private Task StartAgainAsync() =>
        DemoSeeder.SeedAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoAttachmentsTests)));

    private async Task<T> InScopeAsync<T>(Func<AppDbContext, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }
}

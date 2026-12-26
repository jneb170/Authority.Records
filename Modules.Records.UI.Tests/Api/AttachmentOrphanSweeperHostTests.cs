using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;
using Modules.Records.UI.Tests.Demo;
using Shared.Infrastructure.Attachments;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// The daily sweep for leftover attachment files (roadmap 1.8 PR 3b, D15) with the real host's services, whose user is nobody in a
/// background service, and its files on disk. What it decides is in <c>AttachmentOrphanSweeperTests</c>.
/// </summary>
public sealed class AttachmentOrphanSweeperHostTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task The_sweep_runs_with_nobody_signed_in_and_moves_the_leftover_and_not_the_upload()
    {
        using var officer = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var jpeg = AttachmentApiTests.Jpeg();
        var added = await JsonAsync(await officer.PostAsync($"/api/v1/incidents/{await CreateIncidentAsync(officer)}/attachments",
            AttachmentApiTests.Form(jpeg)), HttpStatusCode.Created);
        var uploaded = Assert.Single(Directory.GetFiles(host.AttachmentStoreRoot, "*", SearchOption.AllDirectories));
        var key = Attachment.StorageKeyFor(Guid.NewGuid(), ApiTestHost.AgencyA, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid());
        var leftover = PathOf(key);
        Directory.CreateDirectory(Path.GetDirectoryName(leftover)!);
        await File.WriteAllBytesAsync(leftover, [1, 2, 3]);
        foreach (var file in new[] { uploaded, leftover })
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));

        using var logs = new DemoDatasetSeedTests.CapturingLoggerProvider();
        using var loggers = LoggerFactory.Create(logging => logging.AddProvider(logs));
        using var sweeper = ActivatorUtilities.CreateInstance<AttachmentOrphanSweeper>(host.Services, loggers.CreateLogger<AttachmentOrphanSweeper>());
        Assert.Equal(new AttachmentOrphanSweep(Leftover: 1, SetAside: 1, PutBack: 0, StoodDown: false), await sweeper.RunOnceAsync(CancellationToken.None));

        Assert.StartsWith("Set aside 1 attachment files", Assert.Single(logs.Warnings), StringComparison.Ordinal);
        Assert.False(File.Exists(leftover));
        var setAside = PathOf($"quarantine/leftover/{key}");
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(setAside));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(setAside)!));
        var content = await officer.GetAsync($"/api/v1/attachments/{added.GetProperty("id").GetGuid()}/content");
        Assert.Equal(jpeg, await content.Content.ReadAsByteArrayAsync());
    }

    private string PathOf(string key) => Path.Combine(host.AttachmentStoreRoot, key.Replace('/', Path.DirectorySeparatorChar));
}

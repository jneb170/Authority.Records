using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Mugshots;
using Modules.Records.Application.Tests.ReadModels;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Mugshots;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Audit.Integrity;

/// <summary>
/// Roadmap 1.4 PR 5d: a background job that changes records with set-based updates, which write no change rows, writes one
/// MaintenanceUpdate row naming the job and its count, MAC'd and sealed like any other.
/// </summary>
public sealed class AuditMaintenanceRowTests : IAsyncLifetime
{
    private AuditIntegrityHarness _h = null!;

    public async Task InitializeAsync()
    {
        _h = await AuditIntegrityHarness.SqliteAsync();
        await _h.StartAsync(recordsDatabaseEmpty: true);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Fact]
    public async Task The_legacy_mugshot_repair_names_itself_once_and_its_row_verifies()
    {
        await using (var scope = _h.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var n in new[] { 1, 2 })
            {
                var id = Guid.NewGuid();
                var url = $"{MugshotUrls.LegacyUrlPrefix}{n}.jpg";
                db.Mugshots.Add(new Mugshot(id, AuditIntegrityHarness.Jurisdiction, AuditIntegrityHarness.AgencyA, "a.jpg", "image/jpeg", 10,
                    "uploads/mugshots/a.jpg", url, DateTime.UtcNow));
                db.MugshotReadModels.Add(ReadModelRows.Mugshot(id, AuditIntegrityHarness.Jurisdiction, AuditIntegrityHarness.AgencyA,
                    "a.jpg", "image/jpeg", 10, "uploads/mugshots/a.jpg", url, DateTime.UtcNow, Guid.NewGuid(), DateTime.UtcNow));
            }
            await db.SaveChangesAsync();
        }

        await LegacyMugshotUrlRepair.RepairAsync(_h.Services, NullLogger.Instance);
        await LegacyMugshotUrlRepair.RepairAsync(_h.Services, NullLogger.Instance);

        var row = Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.MaintenanceUpdate));
        Assert.Equal((nameof(LegacyMugshotUrlRepair), (Guid?)null), (row.EventType, row.JurisdictionId));
        Assert.Contains("2 mugshots", row.Message);
        Assert.NotNull(row.RowMac);
        await _h.SealAllAsync();
        Assert.Equal(0, (await _h.VerifyAsync(full: true)).Breaks);
    }
}

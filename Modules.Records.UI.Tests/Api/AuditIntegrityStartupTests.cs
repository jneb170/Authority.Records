using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// Roadmap 1.4 PR 5a through the real host: <c>Program</c> loads the audit key ring and starts the first epoch after
/// migrating and before anything else writes (and, from PR 5b, loads the identifier and user-name keys), and the audit rows the host writes from then on (here, the account rows of
/// a new user) carry a MAC made with that key.
/// </summary>
public sealed class AuditIntegrityStartupTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task The_host_starts_with_its_audit_key_and_first_epoch_and_MACs_the_rows_it_writes()
    {
        await host.CreateUserAsync(RoleNames.Officer);

        using var scope = host.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        // The integrity key, (1.4 PR 5b) the identifier key and the user-name key, and (1.11, D21) the custody key, each
        // generated once.
        var keys = await auth.AuditKeys.AsNoTracking().ToListAsync();
        Assert.Equal([AuditKeyPurposes.Custody, AuditKeyPurposes.Identifier, AuditKeyPurposes.Integrity, AuditKeyPurposes.UserName],
            keys.Select(k => k.Purpose).Order(StringComparer.Ordinal));
        Assert.All(keys, k => Assert.Equal((AuditKeySources.Generated, (DateTime?)null), (k.Source, k.RetiredUtc)));
        var key = keys.Single(k => k.Purpose == AuditKeyPurposes.Integrity);
        var epoch = Assert.Single(await auth.AuditEpochs.AsNoTracking().ToListAsync());
        // A new installation: nothing was there before integrity, so no legacy window and no EpochStarted row.
        Assert.Equal((1, AuditEpochReasons.IntegrityStarted, false), (epoch.Number, epoch.Reason, epoch.LegacyWindowOpen));

        // The account rows the host wrote for the new user. (The test host's own agency settings are written past the
        // application, through a bare context, as anyone with the database could; the sealer would flag those.)
        var app = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rows = await app.AuditLogReadModels.AsNoTracking().ToListAsync();
        var accountRows = rows.Where(r => r.Category == AuditCategories.Account).ToList();
        Assert.NotEmpty(accountRows);
        Assert.All(accountRows, r =>
        {
            Assert.Matches("^[0-9a-f]{64}$", r.RowMac!);
            Assert.Equal(key.Id, r.RowMacKeyId);
        });
        // No EpochStarted row for a new installation; only the rows naming the identifier and user-name keys its tokens are
        // made with (1.4 PR 5b) and the custody key its evidence custody digests are made with (1.11, D21).
        var integrity = rows.Where(r => r.Category == AuditCategories.Integrity).ToList();
        Assert.Equal(3, integrity.Count);
        Assert.All(integrity, r => Assert.Equal(IntegrityActions.KeyRecorded, r.ActionType));
        Assert.Contains(integrity, r => r.Payload.Contains(keys.Single(k => k.Purpose == AuditKeyPurposes.Identifier).Id.ToString()));
        Assert.Contains(integrity, r => r.Payload.Contains(keys.Single(k => k.Purpose == AuditKeyPurposes.UserName).Id.ToString()));
        Assert.Contains(integrity, r => r.Payload.Contains(keys.Single(k => k.Purpose == AuditKeyPurposes.Custody).Id.ToString()));
    }
}

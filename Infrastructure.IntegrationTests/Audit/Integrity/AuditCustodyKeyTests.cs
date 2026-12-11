using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Shared.Infrastructure.Audit.Integrity;

namespace Infrastructure.IntegrationTests.Audit.Integrity;

/// <summary>
/// Roadmap 1.11, D21: the custody key, a key of its own in the audit key ring, made at startup, stored only protected, named in the
/// trail; lost with the Data Protection keys, it is replaced and the trail, an alert and the key ring say that the custody events
/// digested with it can no longer be checked.
/// </summary>
public sealed class AuditCustodyKeyTests : IAsyncLifetime
{
    private AuditIntegrityHarness _h = null!;

    public async Task InitializeAsync()
    {
        _h = await AuditIntegrityHarness.SqliteAsync();
        await _h.StartAllAsync(recordsDatabaseEmpty: true);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Fact]
    public async Task Startup_makes_the_custody_key_stored_only_protected_and_names_it_in_the_trail()
    {
        var key = await _h.CustodyKeys.CurrentAsync();
        Assert.Equal(AuditKeyPurposes.Custody, key.Purpose);
        await using (var auth = _h.RawAccounts())
        {
            var stored = await auth.AuditKeys.AsNoTracking().SingleAsync(k => k.Purpose == AuditKeyPurposes.Custody);
            Assert.Equal((key.Id, AuditKeySources.Generated, (DateTime?)null, (string?)null), (stored.Id, stored.Source, stored.RetiredUtc, stored.KeyCheck));
            Assert.NotNull(stored.ProtectedKey);
        }

        var recorded = Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.KeyRecorded), r => Field(r.Payload, "purpose") == AuditKeyPurposes.Custody);
        Assert.Equal($"Custody event digests are made with audit custody key {key.Id}.", recorded.Message);
        Assert.Equal(key.Id.ToString(), Field(recorded.Payload, "keyId"));
    }

    [Fact]
    public async Task A_lost_custody_key_is_replaced_and_said_so_and_what_it_digested_could_not_be_checked()
    {
        var lost = await _h.CustodyKeys.CurrentAsync();

        await _h.RestartAsync(loseDataProtectionKeys: true);
        await _h.StartAllAsync();

        var current = await _h.CustodyKeys.CurrentAsync();
        Assert.NotEqual(lost.Id, current.Id);
        // Kept, retired, and unreadable: an event naming it could not be checked (CustodyDigest.CheckAsync).
        Assert.Equal((AuditKeyState.Unavailable, (AuditIntegrityKey?)null), await _h.CustodyKeys.FindAsync(lost.Id));
        Assert.Equal(1, await _h.CustodyKeys.UnreadableCountAsync());

        var row = Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.KeyReplaced), r => Field(r.Payload, "purpose") == AuditKeyPurposes.Custody);
        Assert.Equal(("unreadable", "Warning"), (Field(row.Payload, "previous"), row.Severity));
        Assert.Equal(
            $"The audit custody key {lost.Id} could not be read, so key {current.Id} replaced it. Custody events digested with it can no longer be checked.",
            row.Message);

        await using var auth = _h.RawAccounts();
        var alert = Assert.Single(await auth.AuditAlerts.AsNoTracking().Where(a => a.ChainId == AuditChainNames.Key(AuditKeyPurposes.Custody)).ToListAsync());
        Assert.Equal(AuditAlertKinds.KeyUnavailable, alert.Kind);
    }

    [Fact]
    public async Task A_custody_digest_is_made_with_a_custody_key_only()
    {
        var integrity = await _h.Keys.CurrentAsync();
        var refusal = Assert.Throws<InvalidOperationException>(() => CustodyDigest.Stamp(integrity, null!, null!));
        Assert.Contains("custody key", refusal.Message);
    }

    private static string? Field(string payload, string name)
    {
        using var json = JsonDocument.Parse(payload);
        return json.RootElement.TryGetProperty(name, out var value) ? value.ToString() : null;
    }
}

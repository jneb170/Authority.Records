using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// What the audit trail says about the key one purpose's values are made with (roadmap 1.4 PR 5b; the custody key of 1.11 PR
/// 3a-2): a row naming the key in use, and a row when another replaced it, saying whether what the old one made still checks
/// out. Startup runs it for each purpose whose key does not MAC the trail itself (the identifier, user-name and custody keys),
/// after the integrity key and the epoch.
/// </summary>
internal static class AuditKeyTrail
{
    /// <summary>The <c>EventType</c> of the rows this writes.</summary>
    public const string Writer = "AuditKeyRing";

    /// <summary>How a purpose's rows and log lines say what its key makes, and what is lost with it.</summary>
    /// <param name="Name">The purpose as the messages name it: "identifier", "user-name", "custody".</param>
    /// <param name="Recorded">The row naming the key in use; <c>{0}</c> is its id.</param>
    /// <param name="StillReadable">What still works when the replaced key can be read.</param>
    /// <param name="Lost">What no longer works when it cannot, said of the old key ("it").</param>
    /// <param name="LostForAlert">The same, said of "the old one", for the alert.</param>
    public sealed record Wording(string Name, string Recorded, string StillReadable, string Lost, string LostForAlert);

    public static readonly Wording Identifier = Tokens("identifier");
    public static readonly Wording UserName = Tokens("user-name");

    public static readonly Wording Custody = new("custody",
        "Custody event digests are made with audit custody key {0}.",
        "so the custody events digested with it can still be checked",
        "Custody events digested with it can no longer be checked",
        "the custody events digested with the old one can no longer be checked");

    private static Wording Tokens(string name) => new(name,
        $"Audit {name} tokens are made with key {{0}}.",
        "so tokens made with it are still matched",
        "Tokens made with it can no longer be matched",
        "the tokens made with the old one can no longer be matched");

    /// <summary>
    /// Loads <paramref name="ring"/>, making its first key if there is none, and makes the trail say which key the purpose uses.
    /// What happened to a key is worked out from the trail at every start, never remembered from the start that did it, so a
    /// start that stopped, or a row that could not be written, is caught up by the next:
    /// <list type="bullet">
    /// <item>the trail names no key of the purpose yet (its first start, a records database created afresh): a
    /// <see cref="IntegrityActions.KeyRecorded"/> row names the current one;</item>
    /// <item>the trail's latest key of the purpose is another, still readable (a configured key set over a generated one): a
    /// <see cref="IntegrityActions.KeyReplaced"/> row says so, and what it made still checks out;</item>
    /// <item>it is another that cannot be read (the Data Protection keys lost, a configured key changed or removed), or that is
    /// no longer in the accounts database at all (its row deleted or altered): a critical log line, an alert and a
    /// <see cref="IntegrityActions.KeyReplaced"/> row at <c>Warning</c> say what was lost with it.</item>
    /// </list>
    /// The rows are in the system's records chain, MAC'd and sealed, so deleting one is a break.
    /// </summary>
    public static async Task RecordAsync(
        AuditKeyRingBase ring, string purpose, Wording wording,
        IServiceScopeFactory scopes, ILogger logger, AuditAlertBook? alerts, CancellationToken cancellationToken)
    {
        var current = await ring.EnsureLoadedAsync(cancellationToken);
        var recorded = await RecordedKeyAsync(scopes, purpose, cancellationToken);
        if (recorded == current.Id)
            return;

        if (recorded is null)
        {
            await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.KeyRecorded, Writer, "Information", null, null,
                string.Format(System.Globalization.CultureInfo.InvariantCulture, wording.Recorded, current.Id),
                new { purpose, keyId = current.Id }, cancellationToken);
            return;
        }

        var name = wording.Name;
        var (state, _) = await ring.FindAsync(recorded, refreshNow: true, cancellationToken);
        var previous = state switch
        {
            AuditKeyState.Available => "readable",
            AuditKeyState.Unavailable => "unreadable",
            _ => "missing",
        };
        var message = state switch
        {
            AuditKeyState.Available =>
                $"The audit {name} key {recorded} was replaced by key {current.Id}. It can still be read, {wording.StillReadable}.",
            AuditKeyState.Unavailable =>
                $"The audit {name} key {recorded} could not be read, so key {current.Id} replaced it. {wording.Lost}.",
            _ =>
                $"The audit {name} key {recorded} the trail names is not in the accounts database; key {current.Id} replaced it. {wording.Lost}.",
        };
        if (state != AuditKeyState.Available)
        {
            logger.LogCritical(
                "The audit {Purpose} key {KeyId} is {State}; key {NewKeyId} replaced it, and {Lost}.",
                purpose, recorded, previous, current.Id, char.ToLowerInvariant(wording.Lost[0]) + wording.Lost[1..]);
            // CJIS AU-5 (1.4 PR 5e): what the old key made can no longer be matched or checked.
            if (alerts is not null)
                await alerts.OpenOrRaiseAsync(AuditAlertKinds.KeyUnavailable, AuditChainNames.Key(purpose),
                    $"The audit {name} key the trail names is {previous}; a new key replaced it, and {wording.LostForAlert}.",
                    cancellationToken);
        }
        await AuditIntegrityRows.WriteAsync(scopes, logger, IntegrityActions.KeyReplaced, Writer,
            state == AuditKeyState.Available ? "Information" : "Warning", null, null, message,
            new { purpose, keyId = current.Id, previousKeyId = recorded, previous }, cancellationToken);
    }

    /// <summary>The key the trail last named for <paramref name="purpose"/>, or null when it names none.</summary>
    private static async Task<Guid?> RecordedKeyAsync(IServiceScopeFactory scopes, string purpose, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rows = await db.Set<AuditLogReadModel>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.Category == AuditCategories.Integrity && r.EventType == Writer
                && (r.ActionType == IntegrityActions.KeyRecorded || r.ActionType == IntegrityActions.KeyReplaced))
            .OrderByDescending(r => r.OccurredOnUtc)
            .Select(r => r.Payload)
            .ToListAsync(cancellationToken);

        foreach (var payload in rows)
        {
            try
            {
                using var json = JsonDocument.Parse(payload);
                var root = json.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("purpose", out var p) && p.ValueKind == JsonValueKind.String && p.GetString() == purpose
                    && root.TryGetProperty("keyId", out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var keyId))
                    return keyId;
            }
            catch (JsonException)
            {
                // Not a row this step wrote, or one changed since: passed over, never a reason not to start. The verifier
                // reports a row whose content was changed.
            }
        }
        return null;
    }
}

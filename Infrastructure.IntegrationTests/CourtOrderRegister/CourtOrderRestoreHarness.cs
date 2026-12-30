using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A backup of the records database and of the files, taken at any moment of a test and put back at another, with the accounts
/// database and the journal's folder as they are (roadmap 1.20 PR 4c, D29).
/// </summary>
public abstract class CourtOrderRestoreHarness : CourtOrderSharedReportHarness
{
    private SqliteConnection? _backup;
    private Dictionary<string, byte[]> _photos = [];
    private IReadOnlyDictionary<string, byte[]> _files = new Dictionary<string, byte[]>();

    protected CourtOrderRestoreCheck Check => Provider.GetRequiredService<CourtOrderRestoreCheck>();
    protected CourtOrderRestoreStatus Status => Provider.GetRequiredService<CourtOrderRestoreStatus>();

    /// <summary>Whoever is signed in, as the application finds them: by the call that is running, and not by the scope it is in.</summary>
    private readonly AsyncLocal<SignedIn?> _caller = new();
    private bool _checking;

    protected sealed record SignedIn(Guid UserId, Guid AgencyId);

    /// <summary>The check, on the request of <paramref name="caller"/>, which opened a maintenance window, or at start-up, on nobody's.</summary>
    protected async Task<CourtOrderRestoreReport> CheckAsync(SignedIn? caller = null)
    {
        CourtOrderRestoreReport report = null!;
        await RunAsync(caller, async () => report = await Check.RunAsync(CancellationToken.None));
        return report;
    }

    /// <summary>Runs what the host runs, on the request of <paramref name="caller"/> or on nobody's.</summary>
    protected async Task RunAsync(SignedIn? caller, Func<Task> run)
    {
        (_checking, _caller.Value) = (true, caller);
        try
        {
            await run();
        }
        finally
        {
            _checking = false;
        }
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddScoped<ITenantProvider>(_ => new CallersTenant(this));
        // In the host nobody is signed in to the check, and there the user context does not answer "no": it throws.
        var signedIn = services.Last(s => s.ServiceType == typeof(ICurrentUserContext)).ImplementationFactory!;
        services.AddScoped(sp => _checking && _caller.Value is null ? new NobodySignedIn() : (ICurrentUserContext)signedIn(sp));
        services.AddScoped<IModificationContext>(sp =>
        {
            // As the application registers it.
            try { return new UserModificationContext(sp.GetRequiredService<ITenantProvider>().GetUserId()); }
            catch (InvalidOperationException) { return new UserModificationContext(Guid.Empty); }
        });
    }

    /// <summary>What <c>HttpTenantProvider</c> answers: the caller's while a check runs, or nothing, and otherwise the test's own user's.</summary>
    private sealed class CallersTenant(CourtOrderRestoreHarness test) : ITenantProvider
    {
        private Guid? _jurisdictionId;

        private SignedIn Caller => test._checking
            ? test._caller.Value ?? throw new InvalidOperationException("Nobody is signed in.")
            : new SignedIn(test.Acting.UserId, test.Acting.AgencyId);

        public Guid GetJurisdictionId() => _jurisdictionId ?? (Caller is null ? Guid.Empty : test.JurisdictionId);
        public Guid GetAgencyId() => Caller.AgencyId;
        public Guid GetUserId() => Caller.UserId;
        public void SetJurisdictionId(Guid jurisdictionId) => _jurisdictionId = jurisdictionId;
    }

    public override void Dispose()
    {
        base.Dispose();
        _backup?.Dispose();
    }

    protected virtual void BackUpRecords()
    {
        _backup?.Dispose();
        _backup = BackUpSqlite();
    }

    protected virtual void RestoreRecords() => RestoreSqlite(_backup!);

    protected void BackUp()
    {
        BackUpRecords();
        _photos = new Dictionary<string, byte[]>(StoredFiles.Files);
        _files = RecordFiles.Files;
    }

    protected async Task RestoreAsync(bool files = true)
    {
        RestoreRecords();
        if (files)
            await RestoreFilesAsync();
    }

    protected async Task RestoreFilesAsync()
    {
        foreach (var (key, content) in _photos)
            StoredFiles.Files[key] = content;
        foreach (var (key, content) in _files.Where(f => !RecordFiles.Files.ContainsKey(f.Key)))
            await RecordFiles.PutAsync(key, new MemoryStream(content), CancellationToken.None);
    }

    /// <summary>An arrest with everything of its own, removed by an order, and a backup from just before.</summary>
    protected async Task<(Arrested Record, Guid OrderId, List<object> Ids)> RemovedAsync()
    {
        var r = await ArrestWithEverythingAsync();
        var ids = await IdsOfAsync(r.ArrestId);
        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        BackUp();
        await CarryOutAsync(orderId);
        Assert.Empty(await TracesAsync(ids, MayNameIt));
        return (r, orderId, ids);
    }

    /// <summary>Takes evidence in on the record, which the journal knows nothing of: until PR 4d it stands in the way.</summary>
    protected async Task TakeEvidenceAsync(Guid recordId, string type = InvolvementOwnerTypes.Arrest) =>
        await PlantAsync("EvidenceItems", ("OwnerType", type), ("OwnerId", recordId),
            ("PropertyItemId", await PlantAsync("PropertyItems", ("RecordNumber", 7004L), ("Status", RecordStatus.Open))),
            ("Status", EvidenceStatus.InStorage), ("TagNumber", "E-7004"));

    protected async Task ClearTheWayAsync()
    {
        await using var db = CreateDb();
        await db.EvidenceItems.IgnoreQueryFilters().ExecuteDeleteAsync();
    }

    protected async Task<CourtOrderJournalEntry> EntryAsync()
    {
        await using var accounts = CreateAccountsDb();
        return await accounts.CourtOrderJournalEntries.AsNoTracking().SingleAsync();
    }

    /// <summary>Changes the entry in both its homes, as another version of the system would have written it.</summary>
    protected async Task RewriteAsync(
        Action<JsonObject>? content = null, string? disposition = null, int? format = null, bool accounts = true, bool file = true, CourtOrderJournalEntry? of = null)
    {
        var entry = of ?? await EntryAsync();
        var json = JsonNode.Parse(entry.Content)!.AsObject();
        content?.Invoke(json);
        var text = json.ToJsonString();
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
        if (accounts)
            await using (var db = CreateAccountsDb())
                await db.CourtOrderJournalEntries.Where(e => e.Id == entry.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.Content, text).SetProperty(e => e.ContentSha256, digest)
                    .SetProperty(e => e.Disposition, e => disposition ?? e.Disposition).SetProperty(e => e.Format, e => format ?? e.Format));
        if (!file)
            return;
        foreach (var path in new[] { IntentPath(entry.Id), CompletionPath(entry.Id) })
        {
            var node = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
            node["contentSha256"] = digest;
            if (node.ContainsKey("content"))
            {
                node["content"] = text;
                node["disposition"] = disposition ?? node["disposition"]!.GetValue<string>();
                node["format"] = format ?? node["format"]!.GetValue<int>();
            }
            await File.WriteAllTextAsync(path, node.ToJsonString());
        }
    }

    protected string IntentPath(Guid entryId) => Path.Combine(Executor.JournalFolder, $"{entryId:D}.intent.json");
    protected string CompletionPath(Guid entryId) => Path.Combine(Executor.JournalFolder, $"{entryId:D}.complete.json");

    protected async Task<List<AuditLogReadModel>> RowsOfTheCheckAsync()
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.EventType == CourtOrderRestoreCheck.Writer).ToListAsync();
    }

    protected async Task<List<AuditAlert>> AlertsAsync()
    {
        await using var accounts = CreateAccountsDb();
        return await accounts.AuditAlerts.AsNoTracking().Where(a => a.Kind == AuditAlertKinds.RestoredRecords).ToListAsync();
    }
}

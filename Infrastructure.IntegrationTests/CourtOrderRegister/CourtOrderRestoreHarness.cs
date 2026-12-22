using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit.Integrity;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// A backup of the records database and of the files, taken at any moment of a test and put back at another, with the accounts
/// database and the journal's folder as they are (roadmap 1.20 PR 4c, D29).
/// </summary>
public abstract class CourtOrderRestoreHarness : CourtOrderExecutorHarness
{
    private SqliteConnection? _backup;
    private Dictionary<string, byte[]> _photos = [];
    private IReadOnlyDictionary<string, byte[]> _files = new Dictionary<string, byte[]>();

    protected CourtOrderRestoreCheck Check => Provider.GetRequiredService<CourtOrderRestoreCheck>();
    protected CourtOrderRestoreStatus Status => Provider.GetRequiredService<CourtOrderRestoreStatus>();

    protected Task<CourtOrderRestoreReport> CheckAsync() => Check.RunAsync(CancellationToken.None);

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

    protected async Task<CourtOrderJournalEntry> EntryAsync()
    {
        await using var accounts = CreateAccountsDb();
        return await accounts.CourtOrderJournalEntries.AsNoTracking().SingleAsync();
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

    protected async Task<RecordRestrictions> MarksOfAsync(Guid recordId)
    {
        await using var db = CreateDb();
        return (await db.Set<RestrictedRecord>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(r => r.RecordId == recordId))?.Flags
            ?? RecordRestrictions.None;
    }
}

using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// What the tests of data accepted together share (roadmap 1G.0 PR 23, second part, A28): files of a number of clean calls on a connection that asks a person
/// about more than a few, the engine at work until nothing is left to do, and the batch as its sender reads it.
/// </summary>
public abstract class AcceptanceBatchHarness : AcceptanceStopHarness
{
    /// <summary>The connection with drafts on, which asks a person about a file of more than <paramref name="unasked"/> records, or of none.</summary>
    protected async Task<InterfaceConnection> DraftsOnAskingAboveAsync(int unasked, bool anySize = false)
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        await FileRuleAsync(connection, anySize, unasked);
        return connection;
    }

    protected async Task<InterfaceAcceptanceChange> FileRuleAsync(InterfaceConnection connection, bool anySize, int unasked)
    {
        AsAdmin();
        return await Send(new SetInterfaceFileRuleCommand(connection.Id, anySize, unasked, (await ShownAsync(connection)).Files.Revision));
    }

    /// <summary>The calls numbered <paramref name="from"/> on, each clean and each at an address of its own.</summary>
    protected static Row[] Calls(int count, int from = 1) => [.. Enumerable.Range(from, count).Select(Call)];

    /// <summary>The engine at work until it has nothing left to do. Returns how many it answered.</summary>
    protected async Task<int> WorkAsync()
    {
        var answered = 0;
        for (var pass = 0; pass < 100; pass++)
        {
            if (await MakeDraftsAsync() is var made and > 0)
                answered += made;
            else
                return answered;
        }
        throw new InvalidOperationException("The engine does not come to an end.");
    }

    /// <summary>A person uploads the calls as one file; it is processed and the engine decides. Returns the id its page and its batch share.</summary>
    protected async Task<Guid> UploadAsync(InterfaceConnection connection, params Row[] rows)
    {
        AsAdmin();
        var file = await ImportAsync(connection, rows);
        await WorkAsync();
        return file.BatchId;
    }

    protected async Task<InterfaceAcceptanceBatchDto> BatchAsync(InterfaceConnection connection, Guid batchId) =>
        (await Send(new GetInterfaceAcceptanceBatchQuery(connection.Id, batchId)))!;

    protected async Task<InterfaceAcceptanceBatch> StoredBatchAsync(Guid batchId)
    {
        await using var db = CreateDb();
        return await db.InterfaceAcceptanceBatches.IgnoreQueryFilters().AsNoTracking().SingleAsync(b => b.Id == batchId);
    }

    protected async Task<List<InterfaceAcceptanceBatch>> StoredBatchesAsync()
    {
        await using var db = CreateDb();
        return await db.InterfaceAcceptanceBatches.IgnoreQueryFilters().AsNoTracking().OrderBy(b => b.MadeUtc).ToListAsync();
    }

    /// <summary>How many reports the engine has started that no person undid.</summary>
    protected async Task<int> MadeAsync() => (await StoredSuggestionsAsync()).Count(s => s is { Status: InterfaceSuggestionStatus.Accepted, AnsweredByUserId: null });
}

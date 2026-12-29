using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Files;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// What the tests of a connection's trial, limits and stop share (roadmap 1G.0 PR 23, automatic acceptance): a call as the connected
/// system hands it in, the rule's position, the stored connection and its decisions, and a connection the hour's limit has stopped.
/// </summary>
public abstract class AcceptanceStopHarness : SuggestionHarness
{
    protected async Task PositionAsync(InterfaceConnection connection, string kind, InterfaceAcceptancePosition position)
    {
        AsAdmin();
        var shown = await Send(new GetInterfaceAcceptanceQuery(connection.Id));
        await Send(new SetInterfaceAcceptanceCommand(connection.Id, kind, position, null, shown.Kinds.Single(k => k.Kind == kind).Revision));
    }

    /// <summary>A call that needs a report, for the officer dispatch lists, at an address of its own (two at one address may be one event).</summary>
    protected static Row Call(int number) => Needed($"26-{number:0000}") with { Badge = "412", Address = $"{number} Elm St" };

    /// <summary>
    /// The call as the connected system hands it in with its key: as an import, received from nobody and in no file's batch. Then the engine's pass.
    /// </summary>
    protected async Task SystemSendsAsync(InterfaceConnection connection, Row row)
    {
        await SystemSendsOnlyAsync(connection, row);
        await MakeDraftsAsync();
    }

    /// <summary>The same up to the engine: the call is on file, and the engine has not been asked yet.</summary>
    protected async Task SystemSendsOnlyAsync(InterfaceConnection connection, Row row)
    {
        AsAdmin();
        Time.Advance(TimeSpan.FromMinutes(1));
        var receipt = await Send(new ImportInterfaceFileCommand(connection.Id, File(row)));
        await using (var db = CreateDb())
        {
            Assert.Equal(1, await db.InterfaceMessages.IgnoreQueryFilters().Where(m => m.BatchId == receipt.BatchId)
                .ExecuteUpdateAsync(m => m.SetProperty(x => x.ReceivedByUserId, (Guid?)null).SetProperty(x => x.ReceivedByKeyId, Guid.NewGuid())
                    .SetProperty(x => x.AcceptanceBatchId, (Guid?)null)));
            await db.InterfaceAcceptanceBatches.IgnoreQueryFilters().Where(b => b.Id == receipt.BatchId).ExecuteDeleteAsync();
        }
        await RunWorkerAsync();
    }

    protected async Task<List<InterfaceAcceptanceDecision>> DecisionsAsync()
    {
        await using var db = CreateDb();
        return await db.InterfaceAcceptanceDecisions.IgnoreQueryFilters().AsNoTracking().OrderBy(d => d.DecidedUtc).ToListAsync();
    }

    protected async Task<InterfaceConnection> StoredAsync(InterfaceConnection connection)
    {
        await using var db = CreateDb();
        return await db.InterfaceConnections.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == connection.Id);
    }

    protected async Task<InterfaceConnection> DraftsOnWithLimitAsync(int hourly)
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        await using var db = CreateDb();
        Assert.Equal(1, await db.InterfaceConnections.IgnoreQueryFilters().Where(c => c.Id == connection.Id)
            .ExecuteUpdateAsync(c => c.SetProperty(x => x.AcceptanceHourlyLimit, hourly)));
        return connection;
    }

    protected Task<InterfaceAcceptanceDto> ShownAsync(InterfaceConnection connection) => Send(new GetInterfaceAcceptanceQuery(connection.Id));

    protected void AsSecondAdmin()
    {
        ActAs(UserB, AgencyA);
        ActWith(null);
    }

    /// <summary>
    /// Whether the agency requires a second person. Switching that off takes two people itself (<c>AcceptanceSecondPersonEndTests</c>), so here it is stored
    /// as they would have left it.
    /// </summary>
    protected async Task SecondPersonAsync(bool required)
    {
        AsAdmin();
        await using (var db = CreateDb())
        {
            if (!required && await db.AgencyConfigurations.IgnoreQueryFilters()
                    .Where(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.InterfaceSecondPersonActivates)
                    .ExecuteUpdateAsync(c => c.SetProperty(x => x.Value, "Off")) > 0)
                return;
        }
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceSecondPersonActivates, required ? "On" : "Off"));
    }

    protected async Task<List<string>> HistoryOfAsync(InterfaceConnection connection)
    {
        await using var db = CreateDb();
        return await db.InterfaceConnectionChanges.IgnoreQueryFilters().AsNoTracking().Where(c => c.ConnectionId == connection.Id)
            .OrderBy(c => c.ChangedAtUtc).Select(c => c.Summary).ToListAsync();
    }

    /// <summary>A connection with drafts on that the hour's limit of 5 has stopped: five drafts made, the sixth call left waiting.</summary>
    protected async Task<InterfaceConnection> StoppedByTheHourAsync()
    {
        var connection = await DraftsOnWithLimitAsync(hourly: 5);
        for (var call = 1; call <= 6; call++)
            await SystemSendsAsync(connection, Call(call));
        Assert.Equal(InterfaceAcceptanceStopReasons.TooMany, (await StoredAsync(connection)).AcceptanceStopReason);
        return connection;
    }

    protected async Task PutANewMatchingLiveAsync(InterfaceConnection connection, bool acceptanceGoesOn)
    {
        AsAdmin();
        var type = InterfaceMessageTypes.CallForService;
        var mapping = await Send(new CreateInterfaceMappingDraftCommand(connection.Id, type.Key, type.Version, null));
        var draft = await Send(new GetInterfaceMappingQuery(connection.Id, mapping));
        await Send(new SaveInterfaceMappingDraftCommand(connection.Id, mapping, [.. Lines, Copy(CallForServiceMessage.CallId, "Case")], draft.Version.Revision));
        draft = await Send(new GetInterfaceMappingQuery(connection.Id, mapping));
        await Send(new PutInterfaceMappingLiveCommand(connection.Id, mapping, draft.Version.Revision, acceptanceGoesOn));
    }
}

using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Keys;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Interfaces.Simulators;
using Shared.Infrastructure.Persistence;
using Sent = Modules.Records.UI.Demo.DemoDispatchCalls;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The demo's dispatch interface (roadmap 1G.0 PR 10): two connections to the simulated Northline CAD, set up as an administrator
/// sets one up, with its fields and codes matched. One is on, so calls and reports to review arrive
/// (<see cref="NorthlineCadSimulator"/> sends them once the host runs); one is in test and meets a code nobody has matched, so the
/// message monitor and test mode have something to show and no live connection is ever in trouble by design. The visitor's
/// Supervisor role is given <c>interface.read</c>, to look at the interface screens, and <c>interface.review</c>, to work the
/// review queue (its default, which a role edited before the permission existed does not hold, as on a database kept over a
/// deploy), and <c>interface.audit</c>, for the page of what was sent (PR 14b, <see cref="DemoCountyJail"/>); not <c>interface.replay</c> or <c>interface.content</c>.
/// </summary>
/// <remarks>
/// Runs on every start until one of the agency's Northline connections has been turned on, the last step of the set-up: what an
/// administrator then renames, pauses or retires stays so. A start that failed part way is finished by the next. The keys the
/// simulator calls in with are seen to at every start (<see cref="EnsureKeysAsync"/>).
/// </remarks>
internal static class DemoInterfaces
{
    internal const string LiveName = "Northline CAD", TrialName = "Northline CAD upgrade";

    internal static readonly string[] SupervisorGains = [Permissions.InterfaceRead, Permissions.InterfaceReview, Permissions.InterfaceAudit];

    /// <summary>The matching an administrator would make of the simulator's fields.</summary>
    internal static readonly IReadOnlyList<InterfaceMappingLineDto> Lines =
    [
        Copy(CallForServiceMessage.CallNumber, Sent.Field.EventNumber),
        Copy(CallForServiceMessage.CallId, Sent.Field.EventId),
        Copy(CallForServiceMessage.UpdateSequence, Sent.Field.Revision),
        Time(CallForServiceMessage.UpdatedAt, Sent.Field.LastUpdate),
        Time(CallForServiceMessage.ReceivedAt, Sent.Field.CallReceived),
        Time(CallForServiceMessage.DispatchedAt, Sent.Field.Dispatched),
        Time(CallForServiceMessage.EnrouteAt, Sent.Field.EnRoute),
        Time(CallForServiceMessage.ArrivedAt, Sent.Field.OnScene),
        Time(CallForServiceMessage.ClearedAt, Sent.Field.Cleared),
        Copy(CallForServiceMessage.TypeReceived, Sent.Field.Nature),
        Code(CallForServiceMessage.TypeReceivedCode, Sent.Field.Nature),
        Copy(CallForServiceMessage.Priority, Sent.Field.Priority),
        Copy(CallForServiceMessage.Address, Sent.Field.Address),
        Copy(CallForServiceMessage.PlaceName, Sent.Field.CommonName),
        Copy(CallForServiceMessage.City, Sent.Field.City),
        Copy(CallForServiceMessage.Units, Sent.Field.Units),
        Copy(CallForServiceMessage.Officers, Sent.Field.Officers),
        Code(CallForServiceMessage.Officer, Sent.Field.Badge),
        Copy(CallForServiceMessage.Disposition, Sent.Field.Disposition),
        Code(CallForServiceMessage.DispositionCode, Sent.Field.Disposition),
        Copy(CallForServiceMessage.CallerName, Sent.Field.CallerName),
        Copy(CallForServiceMessage.CallerPhone, Sent.Field.CallerPhone),
        Copy(CallForServiceMessage.Remarks, Sent.Field.Comments),
    ];

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        try
        {
            var statuses = await Connections(db, agencyId).Select(c => c.Status).ToListAsync();
            if (statuses.Any(s => s is not (InterfaceConnectionStatus.Setup or InterfaceConnectionStatus.Test)))
            {
                if (sp.GetRequiredService<IAgencyModules>().IsEnabled(agencyId, ModuleCatalog.Interfaces))
                    await EnsureKeysAsync(sp, db, agencyId, NorthlineCadConnector.ConnectorKey, [LiveName, TrialName]);
                return;
            }
            await DemoRelease.GrantSupervisorAsync(sp, db, jurisdictionId, agencyId, SupervisorGains);
            if (!sp.GetRequiredService<IAgencyModules>().IsEnabled(agencyId, ModuleCatalog.Interfaces))
            {
                logger.LogWarning("Demo dataset: the interfaces module is switched off on this database, so the dispatch connection waits until it is on.");
                return;
            }

            // Those an answer may name: the accounts outlive a reset, so an administrator may have deactivated one for good.
            var active = (await sp.GetRequiredService<IUserDirectory>().GetAgencyUsersAsync(agencyId, CancellationToken.None))
                .Where(u => u.IsActive).Select(u => u.UserId).ToHashSet();
            var officers = (await DemoOfficers.FindAsync(sp.GetRequiredService<UserManager<ApplicationUser>>()))
                .Where(o => active.Contains(o.Value)).ToDictionary(o => o.Key, o => o.Value, StringComparer.Ordinal);
            await EnsureAsync(sp.GetRequiredService<ISender>(), db, agencyId, TrialName, officers, turnOn: false);
            await EnsureAsync(sp.GetRequiredService<ISender>(), db, agencyId, LiveName, officers, turnOn: true);
            await EnsureKeysAsync(sp, db, agencyId, NorthlineCadConnector.ConnectorKey, [LiveName, TrialName]);
            logger.LogInformation("Demo dataset: set up the simulated dispatch connections.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not set up the simulated dispatch connections.");
        }
    }

    /// <summary>
    /// Sees that a simulator holds the keys of the agency's connections to it, which it keeps in memory and so has lost since
    /// the last start: each current one is replaced, with its grace period, as an administrator would for a vendor who lost theirs.
    /// Those the demo made (<paramref name="ownNames"/>) get their first, a test key or a live one. One an administrator revoked
    /// stays revoked, and one they made a connection for and gave no key stays without.
    /// </summary>
    internal static async Task EnsureKeysAsync(IServiceProvider sp, AppDbContext db, Guid agencyId, string connectorKey, string[] ownNames)
    {
        if (sp.GetService<SimulatedSystemKeys>() is not { } held)
            return; // A host that shows no demo has no simulator.
        var sender = sp.GetRequiredService<ISender>();
        foreach (var connection in await Connections(db, agencyId, connectorKey).Where(c => c.Status != InterfaceConnectionStatus.Retired).ToListAsync())
        {
            var keys = await sender.Send(new GetInterfaceKeysQuery(connection.Id));
            foreach (var key in keys.Keys.Where(k => k.CanReplace && held.For(connection.Id, k.Mode) is null).ToList())
                await sender.Send(new ReplaceInterfaceKeyCommand(connection.Id, key.Id));
            if (keys.Keys.Count == 0 && ownNames.Contains(connection.Name))
                foreach (var mode in InterfaceConnection.KeyModesFor(connection.Status).Take(1))
                    await sender.Send(new MakeInterfaceKeyCommand(connection.Id, mode));
        }
    }

    private static IQueryable<InterfaceConnection> Connections(AppDbContext db, Guid agencyId, string connectorKey = NorthlineCadConnector.ConnectorKey) =>
        db.InterfaceConnections.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.ConnectorKey == connectorKey);

    /// <summary>Makes the connection called <paramref name="name"/>, or goes on from where a failed start left it.</summary>
    private static async Task EnsureAsync(
        ISender sender, AppDbContext db, Guid agencyId, string name, IReadOnlyDictionary<string, Guid> officers, bool turnOn)
    {
        var id = await Connections(db, agencyId).Where(c => c.Name == name).Select(c => (Guid?)c.Id).FirstOrDefaultAsync()
                 ?? await sender.Send(new CreateInterfaceConnectionCommand(NorthlineCadConnector.ConnectorKey, name));

        if ((await ReadAsync(sender, id)).Status == InterfaceConnectionStatus.Setup)
        {
            await MatchFieldsAsync(sender, id);
            await MatchCodesAsync(sender, id, officers);
            await sender.Send(new StartTestingInterfaceConnectionCommand(id, (await ReadAsync(sender, id)).Version));
        }
        if (turnOn)
            await sender.Send(new ActivateInterfaceConnectionCommand(id, (await ReadAsync(sender, id)).Version));
    }

    private static Task<InterfaceConnectionDto> ReadAsync(ISender sender, Guid id) => sender.Send(new GetInterfaceConnectionQuery(id));

    private static async Task MatchFieldsAsync(ISender sender, Guid id)
    {
        var versions = await sender.Send(new GetInterfaceMappingsQuery(id));
        if (versions.Any(v => v.Status == InterfaceMappingStatus.Live))
            return;
        var type = InterfaceMessageTypes.CallForService;
        var draft = versions.FirstOrDefault(v => v.Status == InterfaceMappingStatus.Draft)?.Id
                    ?? await sender.Send(new CreateInterfaceMappingDraftCommand(id, type.Key, type.Version, null));
        var revision = (await sender.Send(new GetInterfaceMappingQuery(id, draft))).Version.Revision;
        revision = await sender.Send(new SaveInterfaceMappingDraftCommand(id, draft, Lines, revision));
        await sender.Send(new PutInterfaceMappingLiveCommand(id, draft, revision));
    }

    /// <summary>
    /// Answers every code the simulator sends but <see cref="Sent.NotMatched"/>, which waits for the administrator. The badge of
    /// an officer not in <paramref name="officers"/> is answered "not recorded", so their calls come without one and are not held.
    /// </summary>
    private static async Task MatchCodesAsync(ISender sender, Guid id, IReadOnlyDictionary<string, Guid> officers)
    {
        var answers = Sent.Opening.Concat(Sent.ForReport).Select(c => c.Nature).Distinct()
            .Select(nature => new Answer(CallForServiceMessage.TypeListKey, nature,
                nature == Sent.AboutChild ? CallForServiceMessage.AboutChildType : CallForServiceMessage.GeneralType))
            .Append(new Answer(CallForServiceMessage.DispositionListKey, Sent.ReportNeeded, CallForServiceMessage.ReportNeeded))
            .Append(new Answer(CallForServiceMessage.DispositionListKey, Sent.NoReport, CallForServiceMessage.NoReport))
            .Append(new Answer(CallForServiceMessage.DispositionListKey, Sent.GoneOnArrival, CallForServiceMessage.NoReport))
            .Concat(DemoOfficers.All.Select(o => new Answer(CallForServiceMessage.OfficerListKey, o.Badge,
                officers.TryGetValue(o.Key, out var account) ? InterfaceAgencyCodes.CodeOf(account) : null)));
        var answered = (await sender.Send(new GetInterfaceCrosswalksQuery(id)))
            .SelectMany(list => list.Entries.Select(e => (list.ListKey, e.TheirValue))).ToHashSet();
        foreach (var answer in answers.Where(a => !answered.Contains((a.ListKey, a.Theirs))))
            await sender.Send(new SetInterfaceCrosswalkEntryCommand(
                id, answer.ListKey, answer.Theirs,
                answer.Ours is null ? InterfaceCrosswalkDisposition.NotRecorded : InterfaceCrosswalkDisposition.MapTo, answer.Ours, ExpectedRevision: null));
    }

    private sealed record Answer(string ListKey, string Theirs, string? Ours);

    private static InterfaceMappingLineDto Copy(string to, string from) => new(to, InterfaceMappingChangeKind.Copy, [from]);

    private static InterfaceMappingLineDto Code(string to, string from) => new(to, InterfaceMappingChangeKind.Crosswalk, [from]);

    private static InterfaceMappingLineDto Time(string to, string from) =>
        new(to, InterfaceMappingChangeKind.DateTime, [from], Pattern: InterfaceDatePattern.Iso8601);
}

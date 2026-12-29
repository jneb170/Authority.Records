using System.Text;
using Infrastructure.IntegrationTests.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Files;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Calls;

/// <summary>
/// A dispatch file imported through the real pipeline on SQLite (roadmap 1G.0 PR 5a): a connection to the file importer with a
/// live mapping and answered crosswalks, the file uploaded as a person does, and the inbound worker run as the host runs it.
/// </summary>
public abstract class CallHarness : InterfaceMessageHarness
{
    /// <summary>A caller's name and a remark no list, search, log line or report may hold.</summary>
    protected const string CallerName = "Quillfeather Marisol", RemarkText = "Zanzibarred query result";

    protected static readonly Guid Officer = Guid.NewGuid(), Investigator = Guid.NewGuid(), Supervisor = Guid.NewGuid();

    /// <summary>A person of agency A no longer active there.</summary>
    protected static readonly Guid Former = Guid.NewGuid();

    private readonly Dictionary<Guid, (AgencyUserDto User, Guid AgencyId)> _people = [];

    protected const string Header =
        "Call No,Seq,Updated,Received,Cleared,Nature,Final,Pri,Address,Place,City,Units,Officers,Badge,Dispo,Case,Caller,Phone,Remarks";

    /// <summary>The mapping an administrator would write of <see cref="Header"/>.</summary>
    protected static readonly InterfaceMappingLineDto[] Lines =
    [
        Copy(CallForServiceMessage.CallNumber, "Call No"),
        Copy(CallForServiceMessage.UpdateSequence, "Seq"),
        Time24(CallForServiceMessage.UpdatedAt, "Updated"),
        Time24(CallForServiceMessage.ReceivedAt, "Received"),
        Time24(CallForServiceMessage.ClearedAt, "Cleared"),
        Copy(CallForServiceMessage.TypeReceived, "Nature"),
        Answered(CallForServiceMessage.TypeReceivedCode, "Nature"),
        Copy(CallForServiceMessage.TypeClosed, "Final"),
        Answered(CallForServiceMessage.TypeClosedCode, "Final"),
        Copy(CallForServiceMessage.Priority, "Pri"),
        Copy(CallForServiceMessage.Address, "Address"),
        Copy(CallForServiceMessage.PlaceName, "Place"),
        Copy(CallForServiceMessage.City, "City"),
        Copy(CallForServiceMessage.Units, "Units"),
        Copy(CallForServiceMessage.Officers, "Officers"),
        Answered(CallForServiceMessage.Officer, "Badge"),
        Copy(CallForServiceMessage.Disposition, "Dispo"),
        Answered(CallForServiceMessage.DispositionCode, "Dispo"),
        Copy(CallForServiceMessage.DispatchReportNumber, "Case"),
        Copy(CallForServiceMessage.CallerName, "Caller"),
        Copy(CallForServiceMessage.CallerPhone, "Phone"),
        Copy(CallForServiceMessage.Remarks, "Remarks"),
    ];

    protected CallHarness()
    {
        Person(UserA, "Avery Admin", RoleNames.Admin);
        Person(UserB, "Blake Admin", RoleNames.Admin);
        Person(Officer, "Olive Officer", RoleNames.Officer);
        Person(Investigator, "Iris Investigator", RoleNames.Investigator);
        Person(Supervisor, "Sol Supervisor", RoleNames.Supervisor);
        Person(Former, "Fern Former", RoleNames.Officer, active: false);
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IUserDirectory>(_directory = new Directory(_people));
        services.AddScoped<IncidentFactory>();
    }

    private void Person(Guid id, string name, string role, bool active = true, Guid? agencyId = null)
    {
        _people[id] = (new AgencyUserDto(id, name, null, active, [role], JurisdictionId: JurisdictionId), agencyId ?? AgencyA);
        UserNames[id] = name;
        UserAgencies[id] = agencyId ?? AgencyA;
        UserRoles[id] = role;
    }

    /// <summary>Changes the person's account as an administrator would, after what a test did with it as it was.</summary>
    protected void ChangeAccount(Guid id, Func<AgencyUserDto, AgencyUserDto> change) => _people[id] = (change(_people[id].User), _people[id].AgencyId);

    protected static InterfaceMappingLineDto Copy(string to, string from) => new(to, InterfaceMappingChangeKind.Copy, [from]);

    protected static InterfaceMappingLineDto Answered(string to, string from) => new(to, InterfaceMappingChangeKind.Crosswalk, [from]);

    protected static InterfaceMappingLineDto Time24(string to, string from) =>
        new(to, InterfaceMappingChangeKind.DateTime, [from], Pattern: InterfaceDatePattern.MonthDayYear24Hour);

    /// <summary>One row of the dispatch export; what a test does not name is a plain call with no caller and no remarks.</summary>
    protected sealed record Row(string Number)
    {
        public string Seq { get; init; } = "";
        public string Updated { get; init; } = "";
        public string Received { get; init; } = "12/20/2026 14:05";
        public string Cleared { get; init; } = "";
        public string Nature { get; init; } = "THEFT";
        public string Final { get; init; } = "";
        public string Pri { get; init; } = "2";
        public string Address { get; init; } = "500 Oak St";
        public string Place { get; init; } = "";
        public string City { get; init; } = "Plano";
        public string Units { get; init; } = "";
        public string Officers { get; init; } = "";
        public string Badge { get; init; } = "";
        public string Dispo { get; init; } = "";
        public string Case { get; init; } = "";
        public string Caller { get; init; } = "";
        public string Phone { get; init; } = "";
        public string Remarks { get; init; } = "";

        public string Csv => string.Join(',', new[]
        {
            Number, Seq, Updated, Received, Cleared, Nature, Final, Pri, Address, Place, City, Units, Officers, Badge, Dispo, Case, Caller, Phone, Remarks,
        }.Select(v => v.Contains(',') || v.Contains('\n') || v.Contains('"') ? "\"" + v.Replace("\"", "\"\"") + "\"" : v));
    }

    protected static byte[] File(params Row[] rows) => Encoding.UTF8.GetBytes(Header + "\n" + string.Join("\n", rows.Select(r => r.Csv)) + "\n");

    protected void AsAdmin(Guid? agencyId = null)
    {
        ActAs(UserA, agencyId ?? AgencyA);
        ActWith(null);
    }

    /// <summary>Acts as <paramref name="user"/> in their role, each permission at the scope the default role holds it.</summary>
    protected void As(Guid user, params string[] also)
    {
        var (person, agencyId) = _people[user];
        ActAs(user, agencyId);
        var held = RolePermissions.For(person.Roles[0]);
        ActWith(held.Concat(also).ToHashSet(StringComparer.Ordinal), held.Where(p => RolePermissions.ScopeFor(person.Roles[0], p) != PermissionScope.Agency)
            .ToDictionary(p => p, p => RolePermissions.ScopeFor(person.Roles[0], p)));
    }

    /// <summary>
    /// A connection to the file importer in <paramref name="status"/> with <see cref="Lines"/> live, THEFT, ALARM and DISTURBANCE
    /// answered general, RUNAWAY answered about a child, RPT and NR answered, and badge 412 the officer's.
    /// </summary>
    protected async Task<InterfaceConnection> DispatchAsync(
        InterfaceConnectionStatus status = InterfaceConnectionStatus.Live, Guid? agencyId = null, bool answered = true)
    {
        var connection = await ConnectionAsync(status, agencyId, CadFileImportConnector.ConnectorKey);
        AsAdmin(agencyId);
        await PutLiveAsync(connection.Id, Lines);
        if (!answered)
            return connection;
        foreach (var general in new[] { "THEFT", "ALARM", "DISTURBANCE" })
            await AnswerAsync(connection.Id, CallForServiceMessage.TypeListKey, general, CallForServiceMessage.GeneralType);
        await AnswerAsync(connection.Id, CallForServiceMessage.TypeListKey, "RUNAWAY", CallForServiceMessage.AboutChildType);
        await AnswerAsync(connection.Id, CallForServiceMessage.DispositionListKey, "RPT", CallForServiceMessage.ReportNeeded);
        await AnswerAsync(connection.Id, CallForServiceMessage.DispositionListKey, "NR", CallForServiceMessage.NoReport);
        if (agencyId is null || agencyId == AgencyA)
            await AnswerAsync(connection.Id, CallForServiceMessage.OfficerListKey, "412", InterfaceAgencyCodes.CodeOf(Officer));
        return connection;
    }

    protected async Task PutLiveAsync(Guid connectionId, IReadOnlyList<InterfaceMappingLineDto> lines)
    {
        var type = InterfaceMessageTypes.CallForService;
        var id = await Send(new CreateInterfaceMappingDraftCommand(connectionId, type.Key, type.Version, null));
        var draft = await Send(new GetInterfaceMappingQuery(connectionId, id));
        await Send(new SaveInterfaceMappingDraftCommand(connectionId, id, lines, draft.Version.Revision));
        draft = await Send(new GetInterfaceMappingQuery(connectionId, id));
        // Whoever puts it live here says that acceptance goes on (PR 23): a test of the stop a new matching makes sends the command itself.
        await Send(new PutInterfaceMappingLiveCommand(connectionId, id, draft.Version.Revision, AcceptanceGoesOn: true));
    }

    /// <summary>Answers a value: one of our codes for <paramref name="ours"/>, or <paramref name="disposition"/> when that is null.</summary>
    protected async Task AnswerAsync(
        Guid connectionId, string list, string theirs, string? ours,
        InterfaceCrosswalkDisposition disposition = InterfaceCrosswalkDisposition.Unknown)
    {
        var entry = (await Send(new GetInterfaceCrosswalksQuery(connectionId))).Single(l => l.ListKey == list)
            .Entries.SingleOrDefault(e => string.Equals(e.TheirValue, theirs, StringComparison.OrdinalIgnoreCase));
        await Send(new SetInterfaceCrosswalkEntryCommand(
            connectionId, list, theirs, ours is null ? disposition : InterfaceCrosswalkDisposition.MapTo, ours, entry?.Revision));
    }

    /// <summary>Uploads the rows as one file and processes them, a minute after whatever came before.</summary>
    protected async Task<InterfaceBatchDto> ImportAsync(InterfaceConnection connection, params Row[] rows) =>
        await ImportAsync(connection, File(rows));

    protected async Task<InterfaceBatchDto> ImportAsync(InterfaceConnection connection, byte[] file)
    {
        Time.Advance(TimeSpan.FromMinutes(1));
        var receipt = await Send(new ImportInterfaceFileCommand(connection.Id, file));
        await RunWorkerAsync(new Shared.Infrastructure.Interfaces.InboundMessageWorkerOptions { BatchSize = 5_000 });
        return (await Send(new GetInterfaceBatchQuery(receipt.BatchId)))!;
    }

    /// <summary>How many of the batch ended as <paramref name="outcome"/>.</summary>
    protected static int Of(InterfaceBatchDto batch, InterfaceMessageOutcome outcome) => batch.Counts.Where(c => c.Outcome == outcome).Sum(c => c.Messages);

    /// <summary>The calls of agency A as stored, whoever may see them.</summary>
    protected async Task<List<CallForService>> StoredCallsAsync()
    {
        await using var db = CreateDb();
        return await db.CallsForService.IgnoreQueryFilters().AsNoTracking().OrderBy(c => c.CallNumber).ThenBy(c => c.SourceKeyUse).ToListAsync();
    }

    protected async Task<CallForService> StoredCallAsync(string number) => (await StoredCallsAsync()).Single(c => c.CallNumber == number);

    protected async Task RestrictAsync(Guid incidentId, string category = RestrictionCategories.Sensitive)
    {
        As(Supervisor);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incidentId, category, "Named in a pending inquiry."));
    }

    /// <summary>What the report form sends for a report with every field left blank: the server numbers it.</summary>
    protected static IncidentDetails Details() => new() { IncidentNum = string.Empty, LocalNum = string.Empty };

    private Directory _directory = null!;

    /// <summary>
    /// Runs once, the next time anything asks the directory for an agency's users, before it answers: what happens between two steps of
    /// work that asks it in between (the engine asks for a file's uploader after it has looked at the report's marks).
    /// </summary>
    protected Func<Task>? DirectoryHook
    {
        get => _directory.Hook;
        set => _directory.Hook = value;
    }

    private sealed class Directory(Dictionary<Guid, (AgencyUserDto User, Guid AgencyId)> people) : IUserDirectory
    {
        public Func<Task>? Hook { get; set; }

        public async Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default)
        {
            if (Hook is { } hook)
            {
                Hook = null;
                // Outside the caller's flow: what happens meanwhile is somebody else's work, not the engine's (its save guard and
                // system mode are scopes of the flow that began them).
                Task meanwhile;
                using (ExecutionContext.SuppressFlow())
                    meanwhile = Task.Run(hook);
                await meanwhile;
            }
            return people.Values.Where(p => p.AgencyId == agencyId).Select(p => p.User).OrderBy(u => u.DisplayName).ToList();
        }

        public Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(people.TryGetValue(userId, out var person) && person.AgencyId == agencyId);
    }
}

using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Infrastructure.IntegrationTests.Lookups;

/// <summary>The general audit log and who looked whom up (roadmap 1G.1 PR 18a, D34): only who holds <c>lookup.audit</c> is told, and no count says it to anybody else.</summary>
public sealed class AuditLogLookupTests : LookupHarness
{
    private static readonly HashSet<string> Reader = [Permissions.AuditRead];
    private static readonly HashSet<string> Told = [Permissions.AuditRead, Permissions.LookupAudit];

    [Fact]
    public async Task A_reader_without_the_permission_sees_and_counts_the_same_as_if_no_lookup_had_been_run()
    {
        await SetUpAsync();
        var before = await ReadAsync(Reader);
        var incident = await CreateIncidentAsync();
        var held = await RunAsync(Ask(reason: null) with { RecordType = AuditSubjects.Incident, RecordId = incident });
        await HearAsync(held, ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.vehicle", "STOLEN KZR4471"));
        await Send(new GetLookupQuery(held.Id));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(Ask(asked: new LookupFields())));
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new GetLookupQuery(Guid.NewGuid())));

        var told = await ReadAsync(Told);
        string[] lookups = [nameof(RunLookupCommand), GetLookupHandler.AnswerShownAction, "LookupAsked"];
        Assert.All(lookups, l => Assert.Contains(told.Items, i => i.EventType == l || i.ActionType == l));

        var after = await ReadAsync(Reader);
        Assert.DoesNotContain(after.Items, IsOfALookup);
        Assert.Equal(told.Items.Count(i => !IsOfALookup(i)), after.Items.Count);
        Assert.Equal(after.Items.Count, after.TotalCount);
        Assert.True(before.TotalCount <= after.TotalCount);
        Assert.DoesNotContain(after.AvailableActionTypes, a => lookups.Contains(a));
        Assert.DoesNotContain(AuditSubjects.Lookup, after.AvailableRecordTypes);
        // Who is recorded as an operator is an administrator's change like any other.
        Assert.Contains(AuditSubjects.LookupOperator, after.AvailableRecordTypes);
        // Nor does any filter find one.
        Assert.Equal(0, (await ReadAsync(Reader, new AuditLogSearchRequest(ActionType: "LookupAsked", PageSize: 200))).TotalCount);
        Assert.Equal(0, (await ReadAsync(Reader, new AuditLogSearchRequest(RecordType: AuditSubjects.Lookup, PageSize: 200))).TotalCount);
        // Each row that is told to who may be told, looked for by what else it holds: the request, the person with the category, the words.
        var (from, to) = (told.Items.Min(i => i.OccurredOnUtc).AddHours(-1), told.Items.Max(i => i.OccurredOnUtc).AddHours(1));
        foreach (var row in told.Items.Where(IsOfALookup))
        {
            foreach (var search in new AuditLogSearchRequest[]
                     {
                         new(CorrelationId: row.CorrelationId ?? Guid.NewGuid(), PageSize: 200), new(UserId: row.UserId, Category: row.Category, Outcome: row.Outcome, PageSize: 200),
                         new(SearchText: "lookup", FromUtc: from, ToUtc: to, PageSize: 200),
                     })
            {
                Assert.DoesNotContain((await ReadAsync(Reader, search)).Items, i => i.Id == row.Id);
            }
        }
        Assert.Contains((await ReadAsync(Told, new AuditLogSearchRequest(SearchText: "lookup", FromUtc: from, ToUtc: to, PageSize: 200))).Items, IsOfALookup);
    }

    [Fact]
    public async Task The_platforms_own_log_tells_nobody_who_was_looked_up()
    {
        await SetUpAsync();
        var held = await RunAsync();
        await HearAsync(held, ScriptedSwitch.Hit(ScriptedSwitch.National, "ncic.vehicle", "STOLEN KZR4471"));
        await Send(new GetLookupQuery(held.Id));

        ActAs(UserB, Guid.Empty);
        ActInRole(RoleNames.Super);
        var read = await Send(new GetSuperAuditLogsQuery(new AuditLogSearchRequest(PageSize: 200)));

        Assert.NotEmpty(read.Items);
        Assert.DoesNotContain(read.Items, IsOfALookup);
        Assert.Equal(read.Items.Count, read.TotalCount);
        Assert.DoesNotContain(AuditSubjects.Lookup, read.AvailableRecordTypes);
    }

    /// <summary>A request about a lookup that is added later is left out too, or this fails.</summary>
    [Fact]
    public void Every_request_about_one_lookup_is_among_those_left_out()
    {
        var requests = typeof(RunLookupCommand).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false, Namespace: "Modules.Records.Application.Lookups" } && typeof(IBaseRequest).IsAssignableFrom(t))
            .Where(t => t.GetCustomAttributes(typeof(AuditedAttribute), false).Cast<AuditedAttribute>().Any(a => a.Subject == AuditSubjects.Lookup))
            .Select(t => t.Name).Order().ToList();
        Assert.Equal([nameof(GetLookupQuery), nameof(OpenLookupAskedQuery), nameof(RunLookupCommand)], requests);
        // The lists, the log and its copies name no lookup by themselves, and their rows are left out as well.
        string[] others = [nameof(GetMyLookupsQuery), nameof(GetRecordLookupsQuery), nameof(GetLookupLogQuery), nameof(PrintLookupLogCommand), nameof(ExportLookupLogCommand)];
        Assert.All(requests.Concat(others), r => Assert.Contains(r, AuditLogLookups.OfALookup));
        Assert.Contains(AuditEventTypeFormatter.FromType(typeof(LookupAskedDomainEvent)), AuditLogLookups.OfALookup);
    }

    private static bool IsOfALookup(AuditLogEntryDto row) =>
        row.RecordType == AuditSubjects.Lookup || AuditLogLookups.OfALookup.Contains(row.EventType) || AuditLogLookups.OfALookup.Contains(row.ActionType);

    private async Task<AuditLogQueryResult> ReadAsync(HashSet<string> permissions, AuditLogSearchRequest? search = null)
    {
        ActAs(UserB, AgencyA);
        ActWith(permissions);
        try
        {
            return await Send(new GetJurisdictionAuditLogsQuery(search ?? new AuditLogSearchRequest(PageSize: 200)));
        }
        finally
        {
            ActAs(UserA, AgencyA);
            ActInRole(RoleNames.Officer);
        }
    }
}

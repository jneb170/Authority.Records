using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Citations.Queries.GetCitationById;
using Modules.Records.Application.Citations.Queries.GetCitationByRecordNumber;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// Owner decision 7 on #505: a refused attempt at a restricted record the caller cannot see must not take longer to answer
/// than an attempt at a record that does not exist, or timing tells a hidden record apart. The request does the same work
/// either way, its "not found" row and a pending check in one save, and the refused row (roadmap 1.3, D22) is decided and
/// written after the answer, by the refusal drain, without being lost if the process stops first (CJIS AU-2, AU-12).
/// </summary>
/// <remarks>
/// "The same work" is checked on what the request runs against the database, command by command, not on a clock: a
/// wall-clock test would be flaky, and the commands are what took the time.
/// </remarks>
public sealed class RestrictedRefusalTimingTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Officer = RolePermissions.For(RoleNames.Officer);
    private static readonly IReadOnlySet<string> Supervisor = RolePermissions.For(RoleNames.Supervisor);
    private static readonly Guid Outsider = Guid.NewGuid();

    private readonly CommandLog _commands = new();
    private readonly WriterSwitch _writer = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ILoggerProvider>(_commands);
        services.Configure<LoggerFilterOptions>(o => o.MinLevel = LogLevel.Information);
        services.AddScoped<IAuditWriter>(sp => new SwitchedWriter(
            new ScopedAuditWriter(sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<AuditDisplayNameCache>()), _writer));
    }

    private static DateTime YearsAgo(int years) => DateTime.UtcNow.Date.AddYears(-years).AddDays(-10);

    /// <summary>An incident UserA wrote with a 13-year-old suspect: Juvenile, so hidden from an officer who took no part.</summary>
    private async Task<(Guid Id, long Number)> JuvenileIncidentAsync()
    {
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var incidentId = await CreateIncidentAsync();
        var nameId = await CreateNameAsync("YOUNG", "SAM" + Guid.NewGuid().ToString("N")[..6], YearsAgo(13));
        var suspect = await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, nameId, suspect));
        await using var db = CreateDb();
        return (incidentId, await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync());
    }

    /// <summary>A citation UserA wrote, marked Sensitive, so hidden from an officer who took no part.</summary>
    private async Task<(Guid Id, long Number)> SensitiveCitationAsync()
    {
        ActAs(UserA, AgencyA);
        ActWith(Officer);
        var number = await Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), []));
        await using var db = CreateDb();
        var id = await db.Citations.IgnoreQueryFilters().Where(c => c.RecordNumber == number).Select(c => c.Id).SingleAsync();
        db.Set<Modules.Records.Domain.Entities.RestrictedRecord>().Add(new Modules.Records.Domain.Entities.RestrictedRecord(
            id, JurisdictionId, AgencyA, RestrictableRecordTypes.Citation, RecordRestrictions.Sensitive, DateTime.UtcNow));
        await db.SaveChangesAsync();
        return (id, number);
    }

    /// <summary>The database commands <paramref name="send"/> ran, as their text (no values), in order.</summary>
    private async Task<IReadOnlyList<string>> CommandsOf(Func<Task> send)
    {
        _commands.Start();
        try
        {
            await send();
        }
        catch (Exception)
        {
            // A refused print answers by throwing; what it ran is what is compared.
        }
        return _commands.Stop();
    }

    private async Task<List<AuditLogReadModel>> RowsAsync(string eventType)
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.EventType == eventType)
            .OrderBy(a => a.OccurredOnUtc)
            .ToListAsync();
    }

    private async Task<List<RestrictedRefusalCheck>> ChecksAsync()
    {
        await using var db = CreateDb();
        return await db.RestrictedRefusalChecks.AsNoTracking().OrderBy(c => c.OccurredOnUtc).ToListAsync();
    }

    [Fact]
    public async Task A_hidden_restricted_record_and_a_record_that_does_not_exist_cost_the_request_the_same_work()
    {
        var (hiddenId, hiddenNumber) = await JuvenileIncidentAsync();
        ActAs(Outsider, AgencyA);
        ActWith(new HashSet<string>(Officer) { Permissions.RecordsPrint });
        // The user's first request reads what later ones reuse; the comparison starts after it.
        Assert.Null(await Send(new GetIncidentByIdQuery(Guid.NewGuid())));

        var hidden = await CommandsOf(() => Send(new GetIncidentByIdQuery(hiddenId)));
        var missing = await CommandsOf(() => Send(new GetIncidentByIdQuery(Guid.NewGuid())));
        Assert.NotEmpty(hidden);
        Assert.Equal(missing, hidden);

        var hiddenByNumber = await CommandsOf(() => Send(new GetIncidentByRecordNumberQuery(hiddenNumber)));
        var missingByNumber = await CommandsOf(() => Send(new GetIncidentByRecordNumberQuery(987_654_321)));
        Assert.NotEmpty(hiddenByNumber);
        Assert.Equal(missingByNumber, hiddenByNumber);

        // A print refused by throwing, the other way a request answers "not found".
        var hiddenPrint = await CommandsOf(() => Send(new PrintIncidentReportCommand(RecordNumber: hiddenNumber)));
        var missingPrint = await CommandsOf(() => Send(new PrintIncidentReportCommand(RecordNumber: 987_654_322)));
        Assert.NotEmpty(hiddenPrint);
        Assert.Equal(missingPrint, hiddenPrint);

        // Another record type, restricted by a mark rather than by a juvenile: the same shared path, the same work.
        var (citationId, citationNumber) = await SensitiveCitationAsync();
        ActAs(Outsider, AgencyA);
        ActWith(new HashSet<string>(Officer) { Permissions.RecordsPrint });
        var hiddenCitation = await CommandsOf(() => Send(new GetCitationByIdQuery(citationId)));
        var missingCitation = await CommandsOf(() => Send(new GetCitationByIdQuery(Guid.NewGuid())));
        Assert.NotEmpty(hiddenCitation);
        Assert.Equal(missingCitation, hiddenCitation);
        var hiddenCitationByNumber = await CommandsOf(() => Send(new GetCitationByRecordNumberQuery(citationNumber)));
        var missingCitationByNumber = await CommandsOf(() => Send(new GetCitationByRecordNumberQuery(987_654_323)));
        Assert.NotEmpty(hiddenCitationByNumber);
        Assert.Equal(missingCitationByNumber, hiddenCitationByNumber);

        // Nothing was decided while answering: no refused row yet, and each attempt left one check, saved with its row.
        Assert.Empty(await RowsAsync(IRestrictedRecordAccessLog.Refused));
        var checks = await ChecksAsync();
        Assert.Equal(11, checks.Count);
        var notFound = (await RowsAsync(nameof(GetIncidentByIdQuery))).Concat(await RowsAsync(nameof(GetIncidentByRecordNumberQuery)))
            .Concat(await RowsAsync(nameof(PrintIncidentReportCommand))).Concat(await RowsAsync(nameof(GetCitationByIdQuery)))
            .Concat(await RowsAsync(nameof(GetCitationByRecordNumberQuery))).Where(r => r.UserId == Outsider).ToList();
        Assert.Equal(11, notFound.Count);
        Assert.All(notFound, r => Assert.Contains(checks, c => c.CorrelationId == r.CorrelationId && c.OccurredOnUtc == r.OccurredOnUtc));
    }

    [Fact]
    public async Task The_refused_row_is_written_after_the_answer_beside_its_attempt_and_only_for_the_hidden_record()
    {
        var (hiddenId, hiddenNumber) = await JuvenileIncidentAsync();
        ActAs(Outsider, AgencyA);
        ActWith(Officer);
        Assert.Null(await Send(new GetIncidentByIdQuery(hiddenId)));
        Assert.Null(await Send(new GetIncidentByIdQuery(Guid.NewGuid())));
        Assert.Null(await Send(new GetIncidentByRecordNumberQuery(hiddenNumber)));

        Assert.Equal(3, await DrainRefusalChecksAsync());

        var refused = await RowsAsync(IRestrictedRecordAccessLog.Refused);
        Assert.Equal(2, refused.Count);
        Assert.All(refused, r =>
        {
            Assert.Equal((hiddenId, (long?)hiddenNumber, Outsider, AgencyA), (r.AggregateId, r.RecordNumber, r.UserId!.Value, r.AgencyId!.Value));
            Assert.Equal(AuditOutcomes.Denied, r.Outcome);
            Assert.Equal("Warning", r.Severity);
        });
        // Each sits beside its attempt's "not found" row: the same correlation and the same time.
        var attempts = (await RowsAsync(nameof(GetIncidentByIdQuery))).Concat(await RowsAsync(nameof(GetIncidentByRecordNumberQuery)))
            .Where(r => r.UserId == Outsider).ToList();
        Assert.All(refused, r => Assert.Contains(attempts, a =>
            a.CorrelationId == r.CorrelationId && a.OccurredOnUtc == r.OccurredOnUtc && a.Outcome == AuditOutcomes.NotFound));
        Assert.Empty(await ChecksAsync());

        // Nothing is left to decide.
        Assert.Equal(0, await DrainRefusalChecksAsync());
        Assert.Equal(2, (await RowsAsync(IRestrictedRecordAccessLog.Refused)).Count);
    }

    [Fact]
    public async Task A_check_left_by_a_stopped_process_is_decided_by_the_next_and_never_written_twice()
    {
        var (hiddenId, _) = await JuvenileIncidentAsync();
        ActAs(Outsider, AgencyA);
        ActWith(Officer);
        Assert.Null(await Send(new GetIncidentByIdQuery(hiddenId)));

        // The process stops before its drain runs: the check is in the database, saved with the attempt's row.
        var left = Assert.Single(await ChecksAsync());

        // The next process's drain, with none of the first one's memory, decides it.
        var next = ActivatorUtilities.CreateInstance<RestrictedRefusalProcessor>(Provider);
        ActAs(Guid.Empty, Guid.Empty);
        Assert.Equal(1, await next.DrainAsync(CancellationToken.None));
        ActAs(Outsider, AgencyA);
        var refused = Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Refused));
        Assert.Equal(left.Id, refused.Id);

        // A drain stopped after writing the row and before deleting the check: the next finds the row and only deletes it.
        await using (var db = CreateDb())
        {
            db.RestrictedRefusalChecks.Add(left);
            await db.SaveChangesAsync();
        }
        Assert.Equal(1, await DrainRefusalChecksAsync());
        Assert.Equal(refused.Id, Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Refused)).Id);
        Assert.Empty(await ChecksAsync());
    }

    [Fact]
    public async Task A_refused_row_that_cannot_be_written_keeps_its_check_until_a_later_drain_writes_it()
    {
        var (hiddenId, _) = await JuvenileIncidentAsync();
        ActAs(Outsider, AgencyA);
        ActWith(Officer);
        Assert.Null(await Send(new GetIncidentByIdQuery(hiddenId)));

        _writer.FailRefused = true;
        Assert.Equal(0, await DrainRefusalChecksAsync());
        Assert.Empty(await RowsAsync(IRestrictedRecordAccessLog.Refused));
        var kept = Assert.Single(await ChecksAsync());
        Assert.Equal(1, kept.Attempts);
        Assert.True(kept.NextAttemptUtc > DateTime.UtcNow, "A failed check is put off, not taken again at once.");

        // Not due yet, so the next drain leaves it.
        _writer.FailRefused = false;
        Assert.Equal(0, await DrainRefusalChecksAsync());
        Assert.Single(await ChecksAsync());

        // Once due, it is written.
        await using (var db = CreateDb())
            await db.RestrictedRefusalChecks.ExecuteUpdateAsync(set => set.SetProperty(c => c.NextAttemptUtc, DateTime.UtcNow.AddSeconds(-1)));
        Assert.Equal(1, await DrainRefusalChecksAsync());
        Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Refused));
        Assert.Empty(await ChecksAsync());
    }

    [Fact]
    public async Task The_decision_uses_the_permissions_the_request_was_checked_with()
    {
        var (hiddenId, _) = await JuvenileIncidentAsync();
        ActAs(Outsider, AgencyA);
        ActWith(Officer);
        Assert.Null(await Send(new GetIncidentByIdQuery(hiddenId)));

        // The user's roles change before the drain runs: the attempt was still refused, and is recorded as one.
        ActWith(Supervisor);
        var check = Assert.Single(await ChecksAsync());
        Assert.DoesNotContain(Permissions.RestrictedJuvenile, check.ReadGrants());
        Assert.Contains(Permissions.IncidentRead, check.ReadGrants());
        await DrainRefusalChecksAsync();
        Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Refused));
    }

    [Fact]
    public async Task A_page_asking_twice_is_one_look_by_the_attempts_own_times()
    {
        var (hiddenId, _) = await JuvenileIncidentAsync();
        ActAs(Outsider, AgencyA);
        ActWith(Officer);
        Assert.Null(await Send(new GetIncidentByIdQuery(hiddenId)));
        // The second ask's 1.4 row is coalesced, and its check with it.
        Assert.Null(await Send(new GetIncidentByIdQuery(hiddenId)));
        var first = Assert.Single(await ChecksAsync());

        // Checks the 1.4 coalescing does not catch (two asks in flight at once, a refusal by a throw), queued beside the
        // first: the drain's own coalescing decides, by the attempts' own times, however late it runs.
        RestrictedRefusalCheck Like(TimeSpan later, string? session) => RestrictedRefusalCheck.Create(
            first.OccurredOnUtc + later, first.JurisdictionId, first.AgencyId, first.UserId, first.RequestName, first.ReadKind(),
            first.Source, first.ClientAddress, session, Guid.NewGuid(), first.ReadSubjects(), first.ReadGrants());
        await using (var db = CreateDb())
        {
            db.RestrictedRefusalChecks.AddRange(
                Like(TimeSpan.FromSeconds(3), first.SessionId),        // the same look
                Like(TimeSpan.FromSeconds(3), "another-session"),      // another session's look
                Like(TimeSpan.FromSeconds(15), first.SessionId));      // the same session, a look of its own
            await db.SaveChangesAsync();
            // All due now: the drain runs later than all of them.
            await db.RestrictedRefusalChecks.ExecuteUpdateAsync(set => set.SetProperty(c => c.NextAttemptUtc, DateTime.UtcNow.AddSeconds(-1)));
        }

        Assert.Equal(4, await DrainRefusalChecksAsync());
        var refused = await RowsAsync(IRestrictedRecordAccessLog.Refused);
        Assert.Equal(3, refused.Count);
        Assert.Contains(refused, r => r.Id == first.Id);
        Assert.Single(refused, r => r.SessionId == "another-session");
        Assert.Contains(refused, r => r.OccurredOnUtc == first.OccurredOnUtc + TimeSpan.FromSeconds(15));
        Assert.Empty(await ChecksAsync());
    }

    [Fact]
    public async Task A_row_another_drain_wrote_first_settles_the_check_without_an_alert()
    {
        var (hiddenId, _) = await JuvenileIncidentAsync();
        ActAs(Outsider, AgencyA);
        ActWith(Officer);
        Assert.Null(await Send(new GetIncidentByIdQuery(hiddenId)));
        var check = Assert.Single(await ChecksAsync());

        // Another process's drain, on the same database, writes the row between this drain's look and its write, so this
        // write is refused for the row's id.
        _writer.WriteThenFail = true;
        Assert.Equal(1, await DrainRefusalChecksAsync());
        _writer.WriteThenFail = false;

        Assert.Equal(check.Id, Assert.Single(await RowsAsync(IRestrictedRecordAccessLog.Refused)).Id);
        Assert.Empty(await ChecksAsync());
    }

    /// <summary>Keeps the text of each database command run while started: EF Core's "command executed" log, with no values.</summary>
    private sealed class CommandLog : ILoggerProvider
    {
        private readonly object _gate = new();
        private List<string>? _texts;

        public void Start()
        {
            lock (_gate)
                _texts = [];
        }

        public IReadOnlyList<string> Stop()
        {
            lock (_gate)
            {
                var texts = _texts ?? [];
                _texts = null;
                return texts;
            }
        }

        public ILogger CreateLogger(string categoryName) =>
            categoryName == DbLoggerCategory.Database.Command.Name ? new Logger(this) : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public void Dispose()
        {
        }

        private void Add(string text)
        {
            lock (_gate)
                _texts?.Add(text);
        }

        private sealed class Logger(CommandLog log) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (eventId.Id != Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted.Id)
                    return;
                if (state is IReadOnlyList<KeyValuePair<string, object?>> values
                    && values.FirstOrDefault(v => v.Key == "commandText").Value is string text)
                    log.Add(text);
            }
        }
    }

    private sealed class WriterSwitch
    {
        public volatile bool FailRefused;

        /// <summary>A refused row is written, then the write throws, as when another process wrote the same row first.</summary>
        public volatile bool WriteThenFail;
    }

    /// <summary>The harness's writer, which can be made to fail the refused rows only.</summary>
    private sealed class SwitchedWriter(IAuditWriter inner, WriterSwitch state) : IAuditWriter
    {
        public async Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
        {
            var refused = entry.EventType == IRestrictedRecordAccessLog.Refused;
            if (state.FailRefused && refused)
                throw new InvalidOperationException("The audit store is unavailable.");
            await inner.WriteAsync(entry, cancellationToken);
            if (state.WriteThenFail && refused)
                throw new InvalidOperationException("Duplicate key: the row is there already.");
        }
    }
}

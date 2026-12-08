using System.Text;
using FluentValidation;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.Postgres;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// The NIBRS submission's tables (roadmap 1.15, PR 3; "Data and migrations") on SQLite and on PostgreSQL built by the
/// migrations: a submission with its owned items, its file, a response and its result lines saved and read back; every row
/// pinned to its agency; one unsent submission per agency (the filtered unique index, D17); and <c>NibrsReportsCargoTheft</c>
/// refused No once a sent or prepared file reports cargo theft (D8).
/// </summary>
public sealed class NibrsSubmissionPersistenceTests
{
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 8);
    private static readonly DateTime Now = new(2026, 12, 8, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task On_SQLite_a_submission_round_trips_and_stays_in_its_agency()
    {
        using var db = new Sqlite();
        await RoundTripsAsync(db.Context);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_the_migrations_build_tables_a_submission_round_trips_in()
    {
        using var database = new PostgresTestDatabase();
        await using (var migrate = Postgres(database, Guid.Empty))
            await migrate.Database.MigrateAsync();
        await RoundTripsAsync(agency => Postgres(database, agency));
    }

    [Fact]
    public async Task On_SQLite_an_agency_has_one_unsent_submission_at_a_time()
    {
        using var db = new Sqlite();
        await OneUnsentAsync(db.Context);
    }

    [PostgresFact]
    public async Task On_PostgreSQL_the_filtered_unique_index_refuses_a_second_unsent_submission()
    {
        using var database = new PostgresTestDatabase();
        await using (var migrate = Postgres(database, Guid.Empty))
            await migrate.Database.MigrateAsync();
        await OneUnsentAsync(agency => Postgres(database, agency));
        Assert.Contains("IX_NibrsSubmissions_AgencyId_Unsent", database.Query(
            "SELECT indexname FROM pg_indexes WHERE tablename = 'NibrsSubmissions' AND indexdef LIKE '%WHERE%Preparing%Prepared%'"));
    }

    [Fact]
    public async Task Cargo_theft_is_refused_no_once_a_sent_or_prepared_submission_reports_it()
    {
        using var db = new Sqlite();
        var agency = Guid.NewGuid();

        // A prepared 0088 file, not yet sent, binds the agency once sent: No is refused until it is sent or discarded.
        var prepared = await SaveAsync(db.Context, agency, Prepared(agency, sequence: 1, cargoTheft: true));
        var refusal = await Assert.ThrowsAsync<ValidationException>(() =>
            SetAsync(db.Context(agency), agency, ConfigurationKeys.NibrsReportsCargoTheft, "No"));
        Assert.Contains("error 178", refusal.Message);
        await using (var ctx = db.Context(agency))
        {
            (await ctx.NibrsSubmissions.SingleAsync(s => s.Id == prepared)).Discard(Clerk, confirmedNotUploaded: false, Now);
            await ctx.SaveChangesAsync();
        }
        await SetAsync(db.Context(agency), agency, ConfigurationKeys.NibrsReportsCargoTheft, "No");
        await SetAsync(db.Context(agency), agency, ConfigurationKeys.NibrsReportsCargoTheft, "Yes");

        // Sent, it binds the agency for good.
        var sent = await SaveAsync(db.Context, agency, Prepared(agency, sequence: 2, cargoTheft: true));
        await using (var ctx = db.Context(agency))
        {
            (await ctx.NibrsSubmissions.SingleAsync(s => s.Id == sent)).RecordSent(Today, Today, null, Clerk, Now);
            await ctx.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<ValidationException>(() =>
            SetAsync(db.Context(agency), agency, ConfigurationKeys.NibrsReportsCargoTheft, "No"));
        await SetAsync(db.Context(agency), agency, ConfigurationKeys.NibrsReportsCargoTheft, "Yes");

        // Another agency's file does not bind this one, and a file in the short form binds nobody.
        var other = Guid.NewGuid();
        var shortForm = await SaveAsync(db.Context, other, Prepared(other, sequence: 1, cargoTheft: false));
        await using (var ctx = db.Context(other))
        {
            (await ctx.NibrsSubmissions.SingleAsync(s => s.Id == shortForm)).RecordSent(Today, Today, null, Clerk, Now);
            await ctx.SaveChangesAsync();
        }
        await SetAsync(db.Context(other), other, ConfigurationKeys.NibrsReportsCargoTheft, "No");
    }

    [Fact]
    public async Task On_SQLite_the_worker_builds_rebuilds_and_fails_a_submission_and_owned_items_are_guarded()
    {
        using var db = new Sqlite();
        var agency = Guid.NewGuid();
        var id = await SaveAsync(db.Context, agency, Preparing(agency, sequence: 1));

        // The worker adds items to a submission it loaded, restarts from nothing, and fails: the owned rows follow.
        await using (var ctx = db.Context(agency))
        {
            var submission = await ctx.NibrsSubmissions.SingleAsync(s => s.Id == id);
            submission.AddItem(new NibrsSubmissionEntry { Action = NibrsSubmissionAction.ZeroReport, FirstLine = 1, LastLine = 1 });
            await ctx.SaveChangesAsync();
        }
        await using (var ctx = db.Context(agency))
        {
            var submission = await ctx.NibrsSubmissions.SingleAsync(s => s.Id == id);
            Assert.Single(submission.Items);
            submission.RestartPreparation();
            await ctx.SaveChangesAsync();
        }
        await using (var ctx = db.Context(agency))
        {
            var submission = await ctx.NibrsSubmissions.SingleAsync(s => s.Id == id);
            Assert.Empty(submission.Items);
            submission.AddItem(new NibrsSubmissionEntry { Action = NibrsSubmissionAction.ZeroReport, FirstLine = 1, LastLine = 1 });
            submission.MarkFailed("The build stopped.", Now);
            await ctx.SaveChangesAsync();
        }
        await using (var ctx = db.Context(agency))
        {
            var submission = await ctx.NibrsSubmissions.SingleAsync(s => s.Id == id);
            Assert.Equal(NibrsSubmissionStatus.Failed, submission.Status);
            Assert.Empty(submission.Items);
            Assert.False(await ctx.NibrsSubmissions.SelectMany(s => s.Items).AnyAsync());
        }

        // Two clerks recording outcomes on different items of one sent submission: the second save is a conflict, since
        // every item change moves the submission's row and its concurrency token.
        var sent = await SaveAsync(db.Context, agency, Prepared(agency, sequence: 2, zeroReport: true));
        await using (var ctx = db.Context(agency))
        {
            (await ctx.NibrsSubmissions.SingleAsync(s => s.Id == sent)).RecordSent(Today, Today, null, Clerk, Now);
            await ctx.SaveChangesAsync();
        }
        await using var first = db.Context(agency);
        await using var second = db.Context(agency);
        var one = await first.NibrsSubmissions.SingleAsync(s => s.Id == sent);
        var two = await second.NibrsSubmissions.SingleAsync(s => s.Id == sent);
        one.RecordOutcome(one.Items.Single(i => i.Action == NibrsSubmissionAction.Delete).Id, NibrsSubmissionOutcome.Accepted, null, Now);
        two.RecordOutcome(two.Items.Single(i => i.Action == NibrsSubmissionAction.ZeroReport).Id, NibrsSubmissionOutcome.Accepted, null, Now);
        await first.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }

    // ---- Scenarios ----

    private static async Task RoundTripsAsync(Func<Guid, AppDbContext> context)
    {
        var agency = Guid.NewGuid();
        var submission = Prepared(agency, sequence: 1, cargoTheft: true, zeroReport: true);
        var id = await SaveAsync(context, agency, submission);

        Guid responseId;
        await using (var ctx = context(agency))
        {
            var read = await ctx.NibrsSubmissions.SingleAsync(s => s.Id == id);
            Assert.Equal((NibrsSubmissionStatus.Prepared, 2026, 11, "TX0000000", NibrsSubmissionFormat.TexasDpsFlatFile, true),
                (read.Status, read.ReportingYear, read.ReportingMonth, read.Ori, read.Format, read.ReportsCargoTheft));
            Assert.Equal(3, read.Items.Count);
            var delete = read.Items.Single(i => i.Action == NibrsSubmissionAction.Delete);
            Assert.Equal((NibrsReportSourceKind.Incident, NibrsReportType.GroupAIncident, "TX0000000", "26-000007", new DateOnly(2026, 10, 2), 1),
                (delete.SourceKind, delete.ReportType, delete.DeleteOri, delete.DeleteNumber, delete.DeleteDate, delete.DeleteLine));
            var held = read.Items.Single(i => i.Held);
            Assert.Equal((2, "101 T-840"), (held.HeldRuleCount, held.HeldRules));
            Assert.Single(held.ContributingRecordList);
            Assert.Null(read.Items.Single(i => i.Action == NibrsSubmissionAction.ZeroReport).SourceId);

            var file = await ctx.NibrsSubmissionFiles.SingleAsync(f => f.SubmissionId == id);
            Assert.Equal((read.FileSha256, 2, "TX0000000-202611-1.txt"), (file.Sha256, file.LineCount, file.FileName));
            Assert.Equal("D\r\nZ\r\n", Encoding.ASCII.GetString(file.Content));

            read.RecordFileDownloaded(Now);
            read.RecordSent(Today, Today, "DPS-1", Clerk, Now);
            var response = read.RecordResponse(new NibrsSubmissionFileContent("eds.txt", Encoding.ASCII.GetBytes("202611TX0000000\r\n"), 1),
                NibrsSubmissionResponseKind.ErrorDataSet, true, 1, 0, Clerk, Now);
            responseId = response.Id;
            ctx.NibrsSubmissionResponses.Add(response);
            ctx.NibrsSubmissionResults.Add(NibrsSubmissionResult.Returned(read, response, delete, NibrsSubmissionResultKind.Error,
                "797", "1", "2", "26-000007", "NOT ON FILE", 1, "26-000007", 1, Now));
            read.RecordOutcome(delete.Id, NibrsSubmissionOutcome.Rejected, response, Now);
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = context(agency))
        {
            var read = await ctx.NibrsSubmissions.SingleAsync(s => s.Id == id);
            Assert.Equal((NibrsSubmissionStatus.Sent, (DateOnly?)Today, "DPS-1", 1, 1, 1),
                (read.Status, read.SentOn, read.StateReference, read.ResponseCount, read.RejectedCount, read.PendingCount));
            Assert.NotNull(read.FileDownloadedAtUtc);
            var delete = read.Items.Single(i => i.Action == NibrsSubmissionAction.Delete);
            Assert.Equal((NibrsSubmissionOutcome.Rejected, (NibrsOutcomeSource?)NibrsOutcomeSource.Response, (Guid?)responseId),
                (delete.Outcome, delete.OutcomeSource, delete.OutcomeResponseId));
            var response = await ctx.NibrsSubmissionResponses.SingleAsync(r => r.SubmissionId == id);
            Assert.Equal((NibrsSubmissionResponseKind.ErrorDataSet, true, 1), (response.Kind, response.HasEndingRecord, response.MatchedCount));
            var result = await ctx.NibrsSubmissionResults.SingleAsync(r => r.SubmissionId == id);
            Assert.Equal(("797", (Guid?)delete.Id, "NOT ON FILE"), (result.Number, result.ItemId, result.Message));
            // A report's items across submissions, as the preparation will ask (D3, D16).
            Assert.Equal(1, await ctx.NibrsSubmissions.SelectMany(s => s.Items).CountAsync(i => i.SourceId == delete.SourceId));
        }

        // Another agency sees none of it.
        await using (var other = context(Guid.NewGuid()))
        {
            Assert.False(await other.NibrsSubmissions.AnyAsync());
            Assert.False(await other.NibrsSubmissionFiles.AnyAsync());
            Assert.False(await other.NibrsSubmissionResponses.AnyAsync());
            Assert.False(await other.NibrsSubmissionResults.AnyAsync());
            Assert.False(await other.NibrsSubmissions.SelectMany(s => s.Items).AnyAsync());
        }
    }

    private static async Task OneUnsentAsync(Func<Guid, AppDbContext> context)
    {
        var agency = Guid.NewGuid();
        var first = await SaveAsync(context, agency, Prepared(agency, sequence: 1));

        // A second preparation while the first is prepared and unsent.
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => SaveAsync(context, agency, Preparing(agency, sequence: 2)));
        // Another agency is not held back.
        var other = Guid.NewGuid();
        await SaveAsync(context, other, Preparing(other, sequence: 1));

        // Once the first is sent, the next can be prepared.
        await using (var ctx = context(agency))
        {
            (await ctx.NibrsSubmissions.SingleAsync(s => s.Id == first)).RecordSent(Today, Today, null, Clerk, Now);
            await ctx.SaveChangesAsync();
        }
        await SaveAsync(context, agency, Preparing(agency, sequence: 2));
        // The sequence is the agency's own, once each: a discarded one keeps its number.
        await using (var ctx = context(agency))
        {
            var discarded = await ctx.NibrsSubmissions.SingleAsync(s => s.Sequence == 2);
            discarded.MarkFailed("The build stopped.", Now);
            discarded.Discard(Clerk, false, Now);
            await ctx.SaveChangesAsync();
        }
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => SaveAsync(context, agency, Preparing(agency, sequence: 2)));
        await SaveAsync(context, agency, Preparing(agency, sequence: 3));
    }

    // ---- Helpers ----

    private static NibrsSubmission Preparing(Guid agency, int sequence, bool cargoTheft = true, bool zeroReport = false) =>
        new NibrsSubmissionFactory().Prepare(Jurisdiction, agency, 2026, 11, sequence, NibrsSubmissionFormat.TexasDpsFlatFile,
            "TX0000000", cargoTheft, zeroReport, Today, Clerk);

    /// <summary>A prepared submission: a Group A delete (line 1), a held report and, when asked, the zero report (line 2).</summary>
    private static NibrsSubmission Prepared(Guid agency, int sequence, bool cargoTheft = true, bool zeroReport = true)
    {
        var submission = Preparing(agency, sequence, cargoTheft, zeroReport);
        submission.AddItem(new NibrsSubmissionEntry
        {
            Action = NibrsSubmissionAction.Delete,
            SourceKind = NibrsReportSourceKind.Incident,
            SourceId = Guid.NewGuid(),
            SourceRecordNumber = 7,
            DeleteKeys = new NibrsReportKeys("TX0000000", "26-000007", new DateOnly(2026, 10, 2)),
            DeleteLine = 1,
        });
        submission.AddItem(new NibrsSubmissionEntry
        {
            Action = NibrsSubmissionAction.Report,
            SourceKind = NibrsReportSourceKind.Incident,
            SourceId = Guid.NewGuid(),
            SourceRecordNumber = 100,
            ContributingRecords = [new NibrsContributingRecord(NibrsReportSourceKind.Citation, Guid.NewGuid())],
            HoldReasons = ["The NIBRS check finds errors in this report."],
            HeldRules = ["101", "T-840"],
        });
        var lines = "D\r\n";
        if (zeroReport)
        {
            submission.AddItem(new NibrsSubmissionEntry { Action = NibrsSubmissionAction.ZeroReport, FirstLine = 2, LastLine = 2 });
            lines += "Z\r\n";
        }
        var file = submission.MarkPrepared(new NibrsSubmissionFileContent($"TX0000000-202611-{sequence}.txt", Encoding.ASCII.GetBytes(lines), zeroReport ? 2 : 1), Now);
        lock (Files)
            Files[submission.Id] = file!;
        return submission;
    }

    private static async Task<Guid> SaveAsync(Func<Guid, AppDbContext> context, Guid agency, NibrsSubmission submission)
    {
        await using var ctx = context(agency);
        ctx.NibrsSubmissions.Add(submission);
        // The file row MarkPrepared returned is saved beside the submission, as the worker will save it.
        if (submission.HasFile)
            ctx.NibrsSubmissionFiles.Add(FileOf(submission));
        await ctx.SaveChangesAsync();
        return submission.Id;
    }

    private static readonly Dictionary<Guid, NibrsSubmissionStoredFile> Files = [];

    private static NibrsSubmissionStoredFile FileOf(NibrsSubmission submission)
    {
        lock (Files)
            return Files[submission.Id];
    }

    private static readonly Guid Jurisdiction = Guid.NewGuid();

    private static async Task SetAsync(AppDbContext db, Guid agency, string key, string value)
    {
        await using (db)
            await new SetAgencyConfigurationHandler(db, new Tenant(agency), new DefaultRoles())
                .Handle(new SetAgencyConfigurationCommand(key, value), CancellationToken.None);
    }

    private static AppDbContext Postgres(PostgresTestDatabase database, Guid agency) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(database.ConnectionString).Options,
            new Tenant(agency), new TestDomainEventDispatcher());

    private sealed class Sqlite : IDisposable
    {
        private readonly SqliteConnection _connection = new("DataSource=:memory:");
        private readonly DbContextOptions<SqliteTestAppDbContext> _options;

        public Sqlite()
        {
            _connection.Open();
            _options = new DbContextOptionsBuilder<SqliteTestAppDbContext>().UseSqlite(_connection).Options;
            using var context = Context(Guid.Empty);
            context.Database.EnsureCreated();
        }

        public AppDbContext Context(Guid agency) => new SqliteTestAppDbContext(_options, new Tenant(agency), new TestDomainEventDispatcher());

        public void Dispose() => _connection.Dispose();
    }

    private sealed class Tenant(Guid agency) : ITenantProvider
    {
        public Guid GetJurisdictionId() => Jurisdiction;
        public Guid GetAgencyId() => agency;
        public Guid GetUserId() => Clerk;
        public void SetJurisdictionId(Guid id) { }
    }

    private sealed class DefaultRoles : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) => RolePermissions.For(role);
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => RolePermissions.IsGranted(permission, isInRole);
        public void Invalidate(Guid agencyId) { }
    }
}

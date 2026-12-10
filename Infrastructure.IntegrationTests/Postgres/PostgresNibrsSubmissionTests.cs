using System.Diagnostics;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;
using Xunit.Abstractions;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// A month's NIBRS submission prepared on PostgreSQL (roadmap 1.15, PR 4): the queries the in-memory SQLite tests do not
/// translate as PostgreSQL does (the owned items read across submissions for D16 and D3's listing, the incidents' date
/// range over a coalesced instant, the report rows not held by the state), and the volume a month of a mid-sized agency
/// asks of it (Risks, 3): 5,000 incidents prepared within a stated budget.
/// </summary>
[Collection(NibrsSubmissionVolume.Name)]
public sealed class PostgresNibrsSubmissionTests : IDisposable
{
    /// <summary>
    /// Risks, 3: a mid-sized agency's month prepared in minutes at most. 5,000 new robberies, each built with its arrestees
    /// and property, checked and written, and 1,000 accepted reports of the recent window re-evaluated first (D19), measured
    /// at about two and a half minutes on a four-core cloud session; the budget leaves room for a slower runner without
    /// hiding a change that makes the preparation several times slower.
    /// </summary>
    private static readonly TimeSpan VolumeBudget = TimeSpan.FromMinutes(5);

    private const int VolumeIncidents = 5_000;
    private const int VolumeArrests = 5_000;
    private const int VolumeAccepted = 1_000;

    /// <summary>
    /// The window classification the due counts run on a request (D3 (b)): reads and groups, builds no report. Its budget is
    /// a request's, not the worker's.
    /// </summary>
    private static readonly TimeSpan ClassifyBudget = TimeSpan.FromSeconds(30);
    private const string Ori = "TX0000000";

    private static readonly DateOnly Month = FirstOfMonth(DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(-2));

    private readonly PostgresTestDatabase? _database;
    private readonly ITestOutputHelper _output;
    private readonly Guid _user = Guid.NewGuid();

    public PostgresNibrsSubmissionTests(ITestOutputHelper output)
    {
        _output = output;
        if (!PostgresTestServer.IsConfigured)
            return;

        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.EnsureCreated();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    private PostgresTestDatabase Database => _database!;

    public void Dispose() => _database?.Dispose();

    [PostgresFact]
    public async Task On_PostgreSQL_a_month_is_prepared_a_report_at_the_state_waits_and_a_rejected_one_is_listed_until_added()
    {
        await SettingsAsync();
        var fresh = await RobberyAsync("26-PG0001", Month.AddDays(2));
        var accepted = await RobberyAsync("26-PG0002", Month.AddDays(3));
        await AcceptAsync(accepted);
        await using (var db = Database.CreateAppContext())
        {
            // Changed since the state accepted it, with no tracker to see it: D19's live re-evaluation finds it.
            var incident = await db.Incidents.SingleAsync(i => i.Id == accepted);
            incident.AcquireLock(new UserModificationContext(_user), TimeSpan.FromMinutes(30));
            incident.UpdateVictim(incident.Victims.Single().Id, Victim("41"), new UserModificationContext(_user));
            await db.SaveChangesAsync();
        }

        var first = await PrepareAsync(sequence: 1);
        Assert.Equal(NibrsSubmissionStatus.Prepared, first.Status);
        Assert.Equal(NibrsSubmissionAction.Report, first.Items.Single(i => i.SourceId == fresh).Action);
        Assert.Equal(NibrsSubmissionAction.Replace, first.Items.Single(i => i.SourceId == accepted).Action);
        Assert.All(first.Items, i => Assert.False(i.Held, i.HoldReasons));
        await using (var db = Database.CreateAppContext())
        {
            var file = await db.NibrsSubmissionFiles.SingleAsync(f => f.SubmissionId == first.Id);
            Assert.Equal(first.FileSha256, file.Sha256);
        }

        // Sent; the state rejects the new report and has not answered for the replacement.
        await using (var db = Database.CreateAppContext())
        {
            var submission = await db.NibrsSubmissions.SingleAsync(s => s.Id == first.Id);
            // The agency's date, not the UTC date: for some hours after UTC midnight the agency is still on the day before.
            var today = (await Modules.Records.Application.Configurations.AgencyNibrsSettings.GetAsync(db, Database.AgencyId, CancellationToken.None))
                .Today(DateTime.UtcNow);
            submission.RecordSent(today, today, null, _user, DateTime.UtcNow);
            await db.SaveChangesAsync();
            submission.RecordOutcome(submission.Items.Single(i => i.SourceId == fresh).Id, NibrsSubmissionOutcome.Rejected, null, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        // The work queue's submission kinds and a record's last submission (PR 6b): the item awaiting an answer joined to its
        // submission and paged, the rejected one found the latest at the state and built live to see it unchanged.
        await using (var db = Database.CreateAppContext())
        {
            var queue = new GetNibrsSubmittedQueueHandler(db, new TestTenantProvider(Database.TenantId, Database.AgencyId),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<GetNibrsSubmittedQueueHandler>.Instance);
            var awaiting = await queue.Handle(new GetNibrsSubmittedQueueQuery(NibrsSubmittedQueueKind.AwaitingResponse), CancellationToken.None);
            Assert.Equal([accepted], awaiting.Items.Select(i => i.Item.SourceId!.Value));
            var rejected = await queue.Handle(new GetNibrsSubmittedQueueQuery(NibrsSubmittedQueueKind.Rejected), CancellationToken.None);
            Assert.Equal([fresh], rejected.Items.Select(i => i.Item.SourceId!.Value));
            Assert.Empty((await queue.Handle(new GetNibrsSubmittedQueueQuery(NibrsSubmittedQueueKind.RejectedAfterAcceptance), CancellationToken.None)).Items);
            var last = await NibrsLastSubmissions.ForAsync(db, Database.TenantId, NibrsReportSourceKind.Incident, fresh, NibrsReportType.GroupAIncident,
                CancellationToken.None);
            Assert.Equal((first.Id, NibrsSubmissionOutcome.Rejected), (last!.SubmissionId, last.Outcome));
        }

        var second = await PrepareAsync(sequence: 2);
        Assert.DoesNotContain(second.Items, i => i.SourceId == accepted);                  // D16: awaiting its outcome
        Assert.Equal(NibrsHoldReasons.RejectedUnchanged, second.Items.Single(i => i.SourceId == fresh).HoldReasons);
        await DiscardAsync(second.Id);

        var third = await PrepareAsync(sequence: 3, new NibrsPreparationInputs([], first.Id));
        Assert.False(third.Items.Single(i => i.SourceId == fresh).Held);
        Assert.EndsWith("-3.txt", (await FileNameAsync(third.Id)));

        // D20 against what the state holds: the replacement awaits its outcome, the acceptance is dated in the month.
        await using (var db = Database.CreateAppContext())
        {
            Assert.Equal(ZeroReportRefusals.IncidentInMonth, await NibrsDueReports.ZeroReportConflictAtStateAsync(
                db, Database.TenantId, Database.AgencyId, Month, Month.AddMonths(1).AddDays(-1), CancellationToken.None));
        }
    }

    [PostgresFact]
    public async Task On_PostgreSQL_the_unmatched_response_lines_are_listed_by_response_then_line_page_by_page()
    {
        await SettingsAsync();
        await RobberyAsync("26-PG0101", Month.AddDays(2));
        var prepared = await PrepareAsync(sequence: 1);

        // Sent, then two responses whose lines matched no item, saved out of their order.
        Guid first, second;
        await using (var db = Database.CreateAppContext())
        {
            var submission = await db.NibrsSubmissions.SingleAsync(s => s.Id == prepared.Id);
            var today = (await Modules.Records.Application.Configurations.AgencyNibrsSettings.GetAsync(db, Database.AgencyId, CancellationToken.None))
                .Today(DateTime.UtcNow);
            submission.RecordSent(today, today, null, _user, DateTime.UtcNow);
            var now = DateTime.UtcNow;
            var one = submission.RecordResponse(new NibrsSubmissionFileContent("eds-1.txt", "1"u8.ToArray(), 2), NibrsSubmissionResponseKind.ErrorDataSet,
                hasEndingRecord: false, matched: 0, unmatched: 2, _user, now);
            var two = submission.RecordResponse(new NibrsSubmissionFileContent("eds-2.txt", "2"u8.ToArray(), 1), NibrsSubmissionResponseKind.ErrorDataSet,
                hasEndingRecord: false, matched: 0, unmatched: 1, _user, now);
            db.NibrsSubmissionResponses.AddRange(one, two);
            db.NibrsSubmissionResults.Add(NibrsSubmissionResult.Returned(
                submission, two, null, NibrsSubmissionResultKind.Error, "998", "1", null, null, null, null, null, 1, now));
            db.NibrsSubmissionResults.Add(NibrsSubmissionResult.Returned(
                submission, one, null, NibrsSubmissionResultKind.Error, "997", "1", null, "XQ", null, null, "26-NOTHERE", 2, now));
            db.NibrsSubmissionResults.Add(NibrsSubmissionResult.Returned(
                submission, one, null, NibrsSubmissionResultKind.Warning, "996", "1", null, null, null, null, "26-NOTHERE", 1, now));
            await db.SaveChangesAsync();
            (first, second) = (one.Id, two.Id);
        }

        await using (var db = Database.CreateAppContext())
        {
            var handler = new GetNibrsSubmissionResultsHandler(db, new Infrastructure.IntegrationTests.Common.TestTenantProvider(Database.TenantId, Database.AgencyId));
            var page1 = await handler.Handle(new GetNibrsSubmissionResultsQuery(prepared.Id, PageSize: 2), CancellationToken.None);
            Assert.Equal(3, page1.Page.TotalCount);
            Assert.Equal(new (Guid, int, int?, string)[] { (first, 1, 1, "996"), (first, 1, 2, "997") },
                page1.Page.Items.Select(l => (l.ResponseId, l.ResponseSequence, l.ResponseLine, l.Number)));
            var page2 = await handler.Handle(new GetNibrsSubmissionResultsQuery(prepared.Id, PageNumber: 2, PageSize: 2), CancellationToken.None);
            Assert.Equal((second, 2, (int?)1, "998"), page2.Page.Items.Select(l => (l.ResponseId, l.ResponseSequence, l.ResponseLine, l.Number)).Single());
        }
    }

    [PostgresFact]
    public async Task On_PostgreSQL_two_prepares_at_once_leave_one_and_a_prepared_one_is_replaced_until_its_file_is_downloaded()
    {
        await SettingsAsync();
        await RobberyAsync("26-PG0101", Month.AddDays(2));

        // D20 up front: the month has an incident, so no zero report; refused whole, nothing saved.
        Assert.Equal((null, "nibrs.submission.zero-report-not-allowed"), await TryPrepareAsync(zeroReport: true));

        // Two at once: the filtered unique index (or the agency's running number) refuses the second, as in progress.
        var both = await Task.WhenAll(TryPrepareAsync(), TryPrepareAsync());
        var first = Assert.Single(both, r => r.Id is not null).Id!.Value;
        Assert.Equal("nibrs.submission.in-progress", Assert.Single(both, r => r.Id is null).Refusal);
        await using (var db = Database.CreateAppContext())
        {
            var result = await NibrsSubmissionPreparation.RunAsync(db, Database.TenantId, first, NullLogger.Instance, CancellationToken.None);
            Assert.Equal(NibrsPreparationOutcome.Prepared, result.Outcome);
        }

        // D17: prepared and never downloaded, it is replaced in one save (the discard ordered before the insert the index
        // would otherwise refuse).
        var second = (await TryPrepareAsync()).Id!.Value;
        await using (var db = Database.CreateAppContext())
        {
            var statuses = await db.NibrsSubmissions.AsNoTracking().OrderBy(s => s.Sequence).Select(s => s.Status).ToListAsync();
            Assert.Equal([NibrsSubmissionStatus.Discarded, NibrsSubmissionStatus.Preparing], statuses);
            Assert.Equal(NibrsPreparationOutcome.Prepared,
                (await NibrsSubmissionPreparation.RunAsync(db, Database.TenantId, second, NullLogger.Instance, CancellationToken.None)).Outcome);
        }
        await using (var db = Database.CreateAppContext())
        {
            (await db.NibrsSubmissions.SingleAsync(s => s.Id == second)).RecordFileDownloaded(DateTime.UtcNow);
            await db.SaveChangesAsync();
        }
        Assert.Equal((null, "nibrs.submission.unsent-file-downloaded"), await TryPrepareAsync());
    }

    /// <summary>Prepare's handler, as the pipeline would call it for the agency's records clerk: its id, or its refusal's code.</summary>
    private async Task<(Guid? Id, string? Refusal)> TryPrepareAsync(bool zeroReport = false)
    {
        await using var db = Database.CreateAppContext();
        var handler = new PrepareNibrsSubmissionHandler(
            db, new Common.TestTenantProvider(Database.TenantId, Database.AgencyId), new UserModificationContext(_user));
        try
        {
            return (await handler.Handle(new PrepareNibrsSubmissionCommand(Month.Year, Month.Month, zeroReport), CancellationToken.None), null);
        }
        catch (Modules.Records.Domain.Common.Exceptions.DomainException refused)
        {
            return (null, refused.Code);
        }
    }

    [PostgresFact]
    public async Task On_PostgreSQL_a_month_of_five_thousand_incidents_is_prepared_within_its_budget()
    {
        await SettingsAsync();
        for (var batch = 0; batch < VolumeIncidents / 250; batch++)
        {
            await using var db = Database.CreateAppContext();
            for (var i = 0; i < 250; i++)
            {
                var n = batch * 250 + i + 1;
                db.Incidents.Add(Robbery($"26-V{n:D6}", Month.AddDays(n % 28)));
            }
            await db.SaveChangesAsync();
        }

        // The accepted reports D19 re-evaluates at every preparation: robberies of the month before, each accepted as it stands.
        for (var batch = 0; batch < VolumeAccepted / 250; batch++)
        {
            var ids = new List<Guid>();
            await using (var db = Database.CreateAppContext())
            {
                for (var i = 0; i < 250; i++)
                {
                    var n = batch * 250 + i + 1;
                    var incident = Robbery($"26-W{n:D6}", Month.AddMonths(-1).AddDays(n % 28));
                    db.Incidents.Add(incident);
                    ids.Add(incident.Id);
                }
                await db.SaveChangesAsync();
            }
            foreach (var id in ids)
                await AcceptAsync(id);
        }

        // And the arrests D3 (b)'s window classifies, which the due counts classify too on each request: a person's arrests
        // spread over the month, none with a charge, so none is a report but every one is read and grouped.
        var people = new List<Guid>();
        await using (var db = Database.CreateAppContext())
        {
            for (var p = 0; p < VolumeArrests / 5; p++)
            {
                var name = new Name(Database.TenantId, Database.AgencyId, NameTypes.Person, $"VOLUME{p:D5}", "PAT", null, null, null,
                    new DateTime(1980, 1, 1), null, null, null, null, null, null, null, null, null, null, null, true, null);
                db.Names.Add(name);
                people.Add(name.Id);
            }
            await db.SaveChangesAsync();
        }
        for (var batch = 0; batch < VolumeArrests / 500; batch++)
        {
            await using var db = Database.CreateAppContext();
            for (var i = 0; i < 500; i++)
            {
                var n = batch * 500 + i;
                var arrest = new Arrest(Database.TenantId, Database.AgencyId, people[n % people.Count],
                    Month.AddDays(n % 28).ToDateTime(new TimeOnly(10, 0)), $"AR-V{n:D6}", null, AgencyTimeZone.FromConfigValue(null));
                arrest.Open(new UserModificationContext(_user), new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
                db.Arrests.Add(arrest);
            }
            await db.SaveChangesAsync();
        }

        await using (var db = Database.CreateAppContext())
        {
            var settings = await Modules.Records.Application.Configurations.AgencyNibrsSettings.GetAsync(db, Database.AgencyId, CancellationToken.None);
            var classify = Stopwatch.StartNew();
            var set = await Modules.Records.Application.Nibrs.Arrestees.NibrsArresteeLoader.ForWindowAsync(
                db, Database.TenantId, new DateOnly(Month.Year - 1, 1, 1), Month.AddMonths(1).AddDays(-1), settings, CancellationToken.None);
            classify.Stop();
            _output.WriteLine($"{VolumeArrests} arrests classified over D3 (b)'s window in {classify.Elapsed.TotalSeconds:F1} s ({set.Apprehensions.Count} apprehensions).");
            Assert.Equal(VolumeArrests, set.Apprehensions.Sum(a => a.Apprehension.Records.Count));
            Assert.True(classify.Elapsed < ClassifyBudget, $"Classifying {VolumeArrests} arrests took {classify.Elapsed}, over the budget of {ClassifyBudget}.");
        }

        var watch = Stopwatch.StartNew();
        var submission = await PrepareAsync(sequence: 1);
        watch.Stop();
        _output.WriteLine($"{VolumeIncidents} incidents prepared, {VolumeAccepted} accepted re-evaluated, in {watch.Elapsed.TotalSeconds:F1} s ({submission.FileLineCount} lines).");

        Assert.Equal(NibrsSubmissionStatus.Prepared, submission.Status);
        Assert.Equal(VolumeIncidents, submission.Items.Count);  // the accepted reports are unchanged: nothing to send
        Assert.Equal(VolumeIncidents, submission.NewReportCount);
        Assert.True(watch.Elapsed < VolumeBudget, $"Preparing {VolumeIncidents} incidents took {watch.Elapsed}, over the budget of {VolumeBudget}.");
    }

    // ---- Seeding ----

    private static DateOnly FirstOfMonth(DateOnly day) => new(day.Year, day.Month, 1);

    private async Task SettingsAsync()
    {
        await using var db = Database.CreateAppContext();
        void Set(string key, string value) => db.AgencyConfigurations.Add(new AgencyConfiguration(Database.TenantId, Database.AgencyId, key, value));
        Set(ConfigurationKeys.AgencyOri, Ori);
        Set(ConfigurationKeys.NibrsSubmissionStartMonth, NibrsSettings.StartMonth(Month.AddMonths(-1)));
        // Without property the check finds 074 on a robbery: written all the same, so the writer runs over every report.
        Set(ConfigurationKeys.NibrsHoldReportsWithErrors, NibrsSettings.No);
        Set(ConfigurationKeys.NibrsReportsCargoTheft, NibrsSettings.No);
        await db.SaveChangesAsync();
    }

    private static IncidentVictimDetails Victim(string age) => new()
    {
        VictimType = "I", OffenseCodes = ["120"], Age = age, Sex = "F", Race = "W", Injuries = ["N"],
        Relationships = [new NibrsRelationship(1, "ST")],
    };

    private Incident Robbery(string number, DateOnly occurred)
    {
        var context = new UserModificationContext(_user);
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Database.TenantId,
            AgencyId = Database.AgencyId,
            Details = new IncidentDetails { IncidentNum = number, Description = "PostgreSQL submission", LocalNum = string.Empty },
        });
        incident.UpdateDetails(incident.Details, occurred.ToDateTime(new TimeOnly(18, 0), DateTimeKind.Utc), context);
        incident.AddOffense("120", new IncidentOffenseDetails
        {
            AttemptedCompleted = "C", OffenderSuspectedOfUsing = ["N"], BiasMotivations = ["88"], LocationType = "13",
            Weapons = [new NibrsWeapon("12")],
        }, context);
        incident.AddOffender(new IncidentOffenderDetails { Age = "36", Sex = "M", Race = "W" }, context);
        incident.AddVictim(Victim("40"), context);
        incident.Open(context, new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
        return incident;
    }

    private async Task<Guid> RobberyAsync(string number, DateOnly occurred)
    {
        await using var db = Database.CreateAppContext();
        var incident = Robbery(number, occurred);
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return incident.Id;
    }

    private async Task AcceptAsync(Guid incidentId)
    {
        await using var db = Database.CreateAppContext();
        var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incidentId);
        var current = await NibrsReportSources.ForIncidentAsync(db, incident, CancellationToken.None);
        var today = await AgencyTodayAsync(db);
        db.NibrsReportStates.Add(new NibrsReportStateFactory().Accept(
            Database.TenantId, Database.AgencyId, NibrsReportSourceKind.Incident, incidentId, incident.RecordNumber, current.Report!,
            current.Fingerprint!, today.AddDays(-1), null, today, _user, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    private async Task<NibrsSubmission> PrepareAsync(int sequence, NibrsPreparationInputs? inputs = null)
    {
        Guid id;
        await using (var db = Database.CreateAppContext())
        {
            var submission = new NibrsSubmissionFactory().Prepare(
                Database.TenantId, Database.AgencyId, Month.Year, Month.Month, sequence, NibrsSubmissionFormat.TexasDpsFlatFile, Ori,
                reportsCargoTheft: false, zeroReportRequested: false, await AgencyTodayAsync(db), _user, inputs?.Include, inputs?.IncludeRejectedFrom);
            db.NibrsSubmissions.Add(submission);
            await db.SaveChangesAsync();
            id = submission.Id;
        }

        await using (var db = Database.CreateAppContext())
        {
            var result = await NibrsSubmissionPreparation.RunAsync(db, Database.TenantId, id, NullLogger.Instance, CancellationToken.None);
            Assert.Equal(NibrsPreparationOutcome.Prepared, result.Outcome);
        }

        await using (var db = Database.CreateAppContext())
            return await db.NibrsSubmissions.AsNoTracking().SingleAsync(s => s.Id == id);
    }

    /// <summary>The agency's date now, not the UTC date: for some hours after UTC midnight the agency is on the day before.</summary>
    private async Task<DateOnly> AgencyTodayAsync(Modules.Records.Application.Abstractions.IApplicationDbContext db) =>
        (await Modules.Records.Application.Configurations.AgencyNibrsSettings.GetAsync(db, Database.AgencyId, CancellationToken.None)).Today(DateTime.UtcNow);

    private async Task DiscardAsync(Guid id)
    {
        await using var db = Database.CreateAppContext();
        (await db.NibrsSubmissions.SingleAsync(s => s.Id == id)).Discard(_user, confirmedNotUploaded: false, DateTime.UtcNow);
        await db.SaveChangesAsync();
    }

    private async Task<string> FileNameAsync(Guid id)
    {
        await using var db = Database.CreateAppContext();
        return await db.NibrsSubmissionFiles.Where(f => f.SubmissionId == id).Select(f => f.FileName).SingleAsync();
    }
}

/// <summary>
/// The NIBRS submission volume test runs on its own, not beside the rest of the suite: it measures the preparation, and a
/// runner busy with three thousand other tests measures the runner (as <c>AuditWriterTiming</c>; measured at eight minutes
/// beside them, two alone).
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class NibrsSubmissionVolume
{
    public const string Name = "NIBRS submission volume";
}

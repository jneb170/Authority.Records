using System.Text;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Nibrs.Commands;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Nibrs;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// A seeded agency for the NIBRS submission tests (roadmap 1.15, PR 4): complete robberies and Group B arrests dated where
/// a test needs them, acceptance through 1.2's command, a submission asked for through the factory as PR 4b's command will,
/// and the preparation run as the worker runs it, with no signed-in user. Dates follow the clock: the month prepared is the
/// one before last, so it is always in the past and in the agency's current or previous calendar year (D19), whatever day
/// the tests run.
/// </summary>
public abstract class NibrsSubmissionHarness : MasterIndexHarness
{
    protected const string Ori = "TX0000000";

    /// <summary>The month prepared: the one before last.</summary>
    protected static readonly DateOnly Month = FirstOfMonth(DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(-2));

    protected static DateOnly MonthEnd => Month.AddMonths(1).AddDays(-1);

    /// <summary>A day of <see cref="Month"/>.</summary>
    protected static DateOnly Day(int day) => Month.AddDays(day - 1);

    /// <summary>Midday in the agency's zone (18:00 UTC is 12:00 or 13:00 in Chicago): the same date there and in UTC.</summary>
    protected static DateTime At(DateOnly day) => day.ToDateTime(new TimeOnly(18, 0), DateTimeKind.Utc);

    /// <summary>The UTC instant of <paramref name="time"/> on <paramref name="day"/> in the agency's zone (the default, Chicago).</summary>
    protected static DateTime AtLocal(DateOnly day, TimeOnly time) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(time, DateTimeKind.Unspecified), AgencyTimeZone.FromConfigValue(null));

    protected static string StartMonth(DateOnly day) => NibrsSettings.StartMonth(FirstOfMonth(day));

    private static DateOnly FirstOfMonth(DateOnly day) => new(day.Year, day.Month, 1);

    /// <summary>The agency's ORI, its first NIBRS month and whether errors hold a report.</summary>
    protected async Task SetUpAgencyAsync(DateOnly startMonth, bool holdErrors = true, string ori = Ori)
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, ori));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NibrsSubmissionStartMonth, StartMonth(startMonth)));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.NibrsHoldReportsWithErrors, holdErrors ? NibrsSettings.Yes : NibrsSettings.No));
    }

    protected Task SetAsync(string key, string value) => Send(new SetAgencyConfigurationCommand(key, value));

    private static IncidentOffenseDetails Robbery => new()
    {
        AttemptedCompleted = "C",
        OffenderSuspectedOfUsing = ["N"],
        BiasMotivations = ["88"],
        LocationType = "13",
        Weapons = [new NibrsWeapon("12")],
    };

    protected static IncidentVictimDetails Victim(string age) => new()
    {
        VictimType = "I", OffenseCodes = ["120"], Age = age, Sex = "F", Race = "W", Injuries = ["N"],
        Relationships = [new NibrsRelationship(1, "ST")],
    };

    /// <summary>A complete robbery occurring at <paramref name="occurredUtc"/>, opened, its lock held by the acting user.</summary>
    protected async Task<Guid> RobberyAsync(DateTime occurredUtc, string? number = null, string offenderAge = "36", IncidentVictimDetails? victim = null)
    {
        var incidentId = await CreateIncidentAsync(open: false, number: number);
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            incident.UpdateDetails(incident.Details, occurredUtc, new UserModificationContext(UserA));
            await db.SaveChangesAsync();
        }

        await Send(new SaveIncidentOffenseCommand(incidentId, null, "120", Robbery));
        await LinkStolenCashAsync(incidentId);
        await Send(new SaveIncidentOffenderCommand(incidentId, null, new IncidentOffenderDetails { Age = offenderAge, Sex = "M", Race = "W" }));
        await Send(new SaveIncidentVictimCommand(incidentId, null, victim ?? Victim("40")));
        await Send(new SetIncidentCargoTheftCommand(incidentId, false));

        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
            incident.Open(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>()));
            await db.SaveChangesAsync();
        }

        await Send(new AcquireIncidentLockCommand(incidentId));
        return incidentId;
    }

    /// <summary>Moves an opened incident's occurrence (its lock held by the acting user).</summary>
    protected async Task MoveIncidentAsync(Guid incidentId, DateTime occurredUtc)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        incident.UpdateDetails(incident.Details, occurredUtc, new UserModificationContext(UserA));
        await db.SaveChangesAsync();
    }

    protected async Task SetVictimAgeAsync(Guid incidentId, string age)
    {
        Guid victimId;
        await using (var db = CreateDb())
            victimId = (await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incidentId)).Victims.Single().Id;
        await Send(new SaveIncidentVictimCommand(incidentId, victimId, Victim(age)));
    }

    /// <summary>An opened arrest of a person for disorderly conduct (90C, Group B), with its arrestee fields.</summary>
    protected async Task<Guid> DisorderlyConductArrestAsync(DateTime at, string number, Guid? person = null)
    {
        person ??= await CreateNameAsync("Diaz", "Rosa", new DateTime(1990, 1, 1));
        var recordNumber = await Send(new CreateArrestCommand(person.Value, at, [], number));
        Guid arrestId;
        await using (var db = CreateDb())
        {
            var arrest = await db.Arrests.SingleAsync(a => a.RecordNumber == recordNumber);
            arrest.Open(new UserModificationContext(UserA), new DefaultLifecyclePolicy<Arrest>(new DefaultClosePolicy<Arrest>()));
            await db.SaveChangesAsync();
            arrestId = arrest.Id;
        }

        await Send(new AcquireArrestLockCommand(arrestId));
        await Send(new UpdateArrestNibrsCommand(arrestId, new NibrsArresteeDetails
        {
            TypeOfArrest = "O", ArrestOffenseCode = "90C", ArmedWith = [new NibrsWeapon("01")], Age = "36", Sex = "M", Race = "W",
        }));
        return arrestId;
    }

    /// <summary>The date the state accepted a report: after the month prepared, before today.</summary>
    protected static DateOnly AcceptedOn => MonthEnd.AddDays(3);

    protected async Task AcceptIncidentAsync(Guid incidentId, DateOnly? acceptedOn = null)
    {
        var shown = (await Send(new GetIncidentNibrsQuery(incidentId))).ReportStatus!;
        await Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Incident, incidentId, shown.CurrentFingerprint!, acceptedOn ?? AcceptedOn, "DPS-1"));
    }

    protected async Task AcceptArrestAsync(Guid arrestId)
    {
        var shown = (await Send(new GetArrestNibrsQuery(arrestId))).ReportStatus!;
        await Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Arrest, arrestId, shown.CurrentFingerprint!, AcceptedOn, null));
    }

    protected async Task<NibrsReportState?> StoredAsync(NibrsReportSourceKind kind, Guid sourceId)
    {
        await using var db = CreateDb();
        return await db.NibrsReportStates.AsNoTracking().SingleOrDefaultAsync(s => s.SourceKind == kind && s.SourceId == sourceId);
    }

    /// <summary>
    /// A submission asked for through the factory, as <see cref="PrepareNibrsSubmissionCommand"/> creates it: preparing, next in
    /// the agency's sequence, with the clerk's additions kept on it. The command's own tests send the command.
    /// </summary>
    protected async Task<Guid> RequestAsync(
        DateOnly? month = null, bool zeroReport = false, NibrsSubmissionFormat format = NibrsSubmissionFormat.TexasDpsFlatFile,
        string ori = Ori, Guid? agencyId = null, NibrsPreparationInputs? inputs = null)
    {
        var agency = agencyId ?? AgencyA;
        var reporting = month ?? Month;
        await using var db = CreateDb();
        var sequence = await db.NibrsSubmissions.IgnoreQueryFilters().CountAsync(s => s.AgencyId == agency) + 1;
        // PR 3's note: the 0088 form when the setting is Yes or a submission already binds the agency to it.
        var settings = await AgencyNibrsSettings.GetAsync(db, agency, CancellationToken.None);
        var cargoTheft = settings.ReportsCargoTheft || await NibrsSubmissionFacts.CargoTheftLockedAsync(db, agency, CancellationToken.None);
        var submission = new NibrsSubmissionFactory().Prepare(
            JurisdictionId, agency, reporting.Year, reporting.Month, sequence, format, ori, cargoTheft, zeroReport,
            settings.Today(DateTime.UtcNow), UserA, inputs?.Include, inputs?.IncludeRejectedFrom);
        db.NibrsSubmissions.Add(submission);
        await db.SaveChangesAsync();
        return submission.Id;
    }

    /// <summary>The preparation of <paramref name="submissionId"/>, run as the worker runs it: no signed-in user.</summary>
    protected async Task<NibrsPreparationResult> RunPreparationAsync(Guid submissionId)
    {
        var (userId, agencyId) = (Acting.UserId, Acting.AgencyId);
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            await using var db = CreateDb();
            return await NibrsSubmissionPreparation.RunAsync(db, JurisdictionId, submissionId, NullLogger.Instance, CancellationToken.None);
        }
        finally
        {
            ActAs(userId, agencyId);
        }
    }

    /// <summary>Asks for <see cref="Month"/> and prepares it.</summary>
    protected async Task<NibrsSubmission> PrepareAsync(bool zeroReport = false, NibrsPreparationInputs? inputs = null, DateOnly? month = null,
        NibrsSubmissionFormat format = NibrsSubmissionFormat.TexasDpsFlatFile, string ori = Ori)
    {
        var id = await RequestAsync(month, zeroReport, format, ori, inputs: inputs);
        var result = await RunPreparationAsync(id);
        Assert.Equal(NibrsPreparationOutcome.Prepared, result.Outcome);
        return await LoadAsync(id);
    }

    protected async Task<NibrsSubmission> LoadAsync(Guid submissionId)
    {
        await using var db = CreateDb();
        return await db.NibrsSubmissions.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == submissionId);
    }

    protected async Task<string[]> FileLinesAsync(Guid submissionId)
    {
        await using var db = CreateDb();
        var file = await db.NibrsSubmissionFiles.IgnoreQueryFilters().AsNoTracking().SingleAsync(f => f.SubmissionId == submissionId);
        return Encoding.ASCII.GetString(file.Content).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    }

    protected static NibrsSubmissionItem ItemOf(NibrsSubmission submission, Guid sourceId) =>
        submission.Items.Single(i => i.SourceId == sourceId);

    protected static bool Carries(NibrsSubmission submission, Guid sourceId) => submission.Items.Any(i => i.SourceId == sourceId);

    /// <summary>Records <paramref name="submissionId"/> as sent today.</summary>
    protected async Task RecordSentAsync(Guid submissionId)
    {
        await using var db = CreateDb();
        var submission = await db.NibrsSubmissions.SingleAsync(s => s.Id == submissionId);
        // The agency's date, not the UTC date: for some hours after UTC midnight the agency is still on the day before.
        var today = (await AgencyNibrsSettings.GetAsync(db, submission.AgencyId, CancellationToken.None)).Today(DateTime.UtcNow);
        submission.RecordSent(today, today, null, UserA, DateTime.UtcNow);
        await db.SaveChangesAsync();
    }

    /// <summary>Records the clerk's outcome for the item of <paramref name="sourceId"/>.</summary>
    protected async Task RecordOutcomeAsync(Guid submissionId, Guid sourceId, NibrsSubmissionOutcome outcome)
    {
        await using var db = CreateDb();
        var submission = await db.NibrsSubmissions.SingleAsync(s => s.Id == submissionId);
        submission.RecordOutcome(submission.Items.Single(i => i.SourceId == sourceId).Id, outcome, null, DateTime.UtcNow);
        await db.SaveChangesAsync();
    }

    protected async Task DiscardAsync(Guid submissionId)
    {
        await using var db = CreateDb();
        var submission = await db.NibrsSubmissions.SingleAsync(s => s.Id == submissionId);
        submission.Discard(UserA, confirmedNotUploaded: false, DateTime.UtcNow);
        await db.SaveChangesAsync();
    }

    /// <summary>The worker over the harness's services, as the UI host registers it.</summary>
    protected NibrsSubmissionWorker Worker() =>
        new(Provider, new StartedLifetime(), Options.Create(new NibrsSubmissionWorkerOptions()), NullLogger<NibrsSubmissionWorker>.Instance);

    /// <summary>One pass of the worker, as the host runs it, with no signed-in user.</summary>
    protected async Task<int> RunWorkerAsync()
    {
        var (userId, agencyId) = (Acting.UserId, Acting.AgencyId);
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            return await Worker().RunOnceAsync(CancellationToken.None);
        }
        finally
        {
            ActAs(userId, agencyId);
        }
    }

    private sealed class StartedLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }
}

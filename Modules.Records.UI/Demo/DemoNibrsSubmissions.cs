using System.Globalization;
using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Persistence;
using Eds = Modules.Records.Domain.Common.Nibrs.Submission.NibrsResponseLayouts.ErrorDataSet;
using Wds = Modules.Records.Domain.Common.Nibrs.Submission.NibrsResponseLayouts.WarningDataSet;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The demo agency's NIBRS submissions (roadmap 1.15 PR 6b, "How the demo keeps working"), so a visitor finds a month the
/// state answered and can prepare the next one:
/// <list type="bullet">
/// <item>its first NIBRS month (<c>NibrsSubmissionStartMonth</c>): the month of the earliest seeded incident's DE 3, so every
/// seeded report is the agency's to send and no month before it is owed;</item>
/// <item>its first submission, closed: the file it sent thirteen days ago held the two reports old enough to be in it, the
/// Lantern Hill Park narcotics incident (26-004102) and Kevin Doyle's open-container citation, a Group B arrest report (90G). The
/// state answered the next day. Its Error Data Set rejected the citation with FBI error 720, "Group B add cannot predate NIBRS
/// start date": DPS had keyed the agency's base date as the day the file arrived rather than the first of its first month. The
/// citation is right as it stands, so it waits in the work queue as rejected and unchanged, for the clerk to add to the next
/// preparation once DPS corrects the date (D3 (f)). Its Warning Data Set carried the FBI's data quality check 1318 on the
/// narcotics report: drug equipment seized with a value of $1.00, the value NIBRS takes when none is known (the glass pipe,
/// <see cref="DemoProperty"/>). With the ending record loaded the clerk accepted the rest, so the narcotics report is accepted
/// with a warning, the acceptance <see cref="DemoNibrsReports"/> records for it, now from the state's answer (D14);</item>
/// <item>the Supervisor role's <c>nibrs.submit</c> (restricted access, D23), as it has <c>release.issue</c>, so a visitor
/// prepares a month (counted as a create, <c>DemoRateLimitBehavior</c>), downloads its file of fictional data and records it
/// sent.</item>
/// </list>
/// The months after the first submission's are left to prepare. The file is written by the agency's real writer and the two
/// responses are real EDS and WDS records, matched to the file's lines as a loaded response is
/// (<see cref="NibrsResponseMatching"/>), and the outcomes reach the report states through the same code as the clerk's
/// acceptance (<see cref="NibrsSubmissionOutcomes"/>), dated in the past. Nothing is sent anywhere.
/// <para>
/// Runs on every start, after <see cref="DemoNibrsReports"/>, and is idempotent: the start month only while it is not set
/// (a deleted setting counts as set), the grant only while the agency has no submission and the role lacks it (once the
/// seed is done an administrator's later removal is kept, as <see cref="DemoRelease"/> keeps theirs), and the submission
/// only while the agency has none, so a visitor's submissions are
/// kept until the nightly reset. The submission is left out, logged, when its reports no longer fit the story (a visitor's
/// edit or deletion, a report the check now holds, the narcotics report's state no longer accepted). A database seeded
/// before this step is one: its arrests' arrestee fields were filled already, so <see cref="DemoNibrs"/> does not give the
/// narcotics arrest its DE 45 (its citations get theirs on the first start) and the check holds the report (601) until the
/// nightly reset reseeds it; the start month and the grant are set all the same.
/// </para>
/// </summary>
internal static class DemoNibrsSubmissions
{
    /// <summary>The Lantern Hill Park narcotics incident: accepted, with a warning.</summary>
    internal const string NarcoticsIncident = "26-004102";

    /// <summary>The open-container citation's seed key: rejected.</summary>
    internal const string ContainerCitation = "doyle-container";

    internal const string StateReference = "DPS-BATCH-104382";
    internal const string RejectionNumber = "720";
    internal const string WarningNumber = "1318";
    internal const string RejectionMessage = "GROUP B ADD CANNOT PREDATE NIBRS START DATE";
    internal const string WarningMessage = "DRUG EQUIPMENT VIOLATIONS, PROPERTY";

    /// <summary>Days before the seeding day: prepared, downloaded and sent; answered the next day.</summary>
    internal const int AnsweredDaysAgo = DemoNibrsReports.NarcoticsAcceptedDaysAgo;
    internal const int SentDaysAgo = AnsweredDaysAgo + 1;

    internal static readonly string[] SupervisorGains = [Permissions.NibrsSubmit];

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        Guid userId;
        try
        {
            userId = sp.GetRequiredService<ITenantProvider>().GetUserId();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: no acting user for the NIBRS submissions.");
            return;
        }

        await TryAsync(logger, "set the first NIBRS month", () => EnsureStartMonthAsync(sp, db, agencyId, userId));
        // Only until the agency has a submission, as DemoRelease grants only until its seed is done: an administrator who
        // later takes nibrs.submit away from the Supervisor keeps it taken away across restarts.
        await TryAsync(logger, "give the Supervisor role nibrs.submit", async () =>
        {
            if (!await db.NibrsSubmissions.IgnoreQueryFilters().AnyAsync(s => s.AgencyId == agencyId))
                await DemoRelease.GrantSupervisorAsync(sp, db, jurisdictionId, agencyId, SupervisorGains);
        });
        await TryAsync(logger, "seed the first NIBRS submission", async () =>
        {
            try
            {
                await new Seeding(db, jurisdictionId, agencyId, userId, await DemoOfficers.AuthorsAsync(sp, userId), logger).RunAsync();
            }
            finally
            {
                // A seed that failed part way leaves nothing tracked for a later step's save to write.
                db.ChangeTracker.Clear();
            }
        });
    }

    private static async Task TryAsync(ILogger logger, string what, Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not {What}.", what);
        }
    }

    /// <summary>The month of the earliest seeded incident's DE 3, through the settings command (its checks apply), while unset.</summary>
    private static async Task EnsureStartMonthAsync(IServiceProvider sp, AppDbContext db, Guid agencyId, Guid userId)
    {
        if (await db.AgencyConfigurations.IgnoreQueryFilters()
                .AnyAsync(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.NibrsSubmissionStartMonth))
            return;

        // The seeded weeks' incidents only (the seed's user or a demo officer created them): a visitor's incident dated years back must not make every
        // month since then owed, nor must the year of history the demo agency wrote before (DemoDataset.History.cs), which is no report the
        // agency owes the state.
        var authors = await DemoOfficers.AuthorsAsync(sp, userId);
        var seededWeeks = DemoDataset.SeededWeekIncidentNumbers;
        var incidents = await db.Incidents.AsNoTracking()
            .Where(i => i.AgencyId == agencyId && authors.Contains(i.CreatedBy) && i.OccurredOn != null && seededWeeks.Contains(i.IncidentNum))
            .ToListAsync();
        DateTime? earliest = null;
        foreach (var incident in incidents)
        {
            if (await IncidentNibrsSupport.IncidentLocalDateAsync(db, incident, CancellationToken.None) is { } local
                && (earliest is null || local < earliest))
            {
                earliest = local;
            }
        }
        if (earliest is not { } first)
            return;

        await sp.GetRequiredService<ISender>().Send(new SetAgencyConfigurationCommand(
            ConfigurationKeys.NibrsSubmissionStartMonth, first.ToString("yyyy-MM", CultureInfo.InvariantCulture)));
        db.ChangeTracker.Clear();
    }

    private sealed class Seeding(AppDbContext db, Guid jurisdictionId, Guid agencyId, Guid userId, Guid[] authors, ILogger logger)
    {
        public async Task RunAsync()
        {
            // A visitor's submissions, or this seed's, are kept until the nightly reset.
            if (await db.NibrsSubmissions.IgnoreQueryFilters().AnyAsync(s => s.AgencyId == agencyId))
                return;

            var settings = await NibrsSubmissionSettings.ReadAsync(db, agencyId, CancellationToken.None);
            if (settings.StartMonth is not { } startMonth || !NibrsSettings.IsValidOri(settings.Nibrs.Ori))
            {
                logger.LogInformation("Demo dataset: the first NIBRS submission needs the agency's ORI and first NIBRS month.");
                return;
            }

            var narcotics = await NarcoticsAsync();
            var citation = await CitationAsync(settings.Nibrs);
            if (narcotics is null || citation is null)
                return;

            var today = settings.Nibrs.Today(DateTime.UtcNow);
            var sentOn = today.AddDays(-SentDaysAgo);
            var answeredOn = today.AddDays(-AnsweredDaysAgo);
            var arrestDate = citation.Report.Arrestee.ArrestDate;
            if (narcotics.Report.Administrative.IncidentDate is not { } incidentDate
                || incidentDate >= sentOn || arrestDate >= sentOn || incidentDate < startMonth || arrestDate < startMonth)
            {
                logger.LogInformation("Demo dataset: the first NIBRS submission's reports are not dated before it was sent.");
                return;
            }

            // The month of the later report, so the file takes both (D3: every report dated on or before its last day).
            var later = incidentDate > arrestDate ? incidentDate : arrestDate;
            var month = new DateOnly(later.Year, later.Month, 1);
            DateTime At(DateOnly day, int hour, int minute) =>
                TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(hour, minute)), settings.Nibrs.TimeZone);

            // Asked for, built and written as the preparation would: a first report each, Group A before Group B (D11).
            var format = settings.Nibrs.State.NibrsSubmissionFormat;
            var submission = new NibrsSubmissionFactory().Prepare(
                jurisdictionId, agencyId, month.Year, month.Month, sequence: 1, format, settings.Nibrs.Ori,
                settings.Nibrs.ReportsCargoTheft, zeroReportRequested: false, sentOn, userId);
            var header = new NibrsSubmissionHeader(settings.Nibrs.Ori, month.Year, month.Month, sentOn, settings.Nibrs.ReportsCargoTheft);
            var file = NibrsSubmissionWriters.For(format).WriteFile(
                header, [NibrsFileEntry.First(narcotics.Report), NibrsFileEntry.First(citation.Report)], zeroReport: false, fileNumber: 1);
            if (file.Items.Count != 2 || !file.Items.All(i => i.IsWritten))
            {
                logger.LogInformation("Demo dataset: the writer refused a report of the first NIBRS submission.");
                return;
            }

            static NibrsSubmissionEntry Entry<T>(Built<T> built, NibrsFileItem written) where T : INibrsReport => new()
            {
                Action = NibrsSubmissionAction.Report,
                SourceKind = built.Kind,
                SourceId = built.Id,
                SourceRecordNumber = built.RecordNumber,
                Report = built.Report,
                ContributingRecords = built.Contributing,
                FirstLine = written.FirstLine,
                LastLine = written.LastLine,
            };
            submission.AddItem(Entry(narcotics, file.Items[0]));
            submission.AddItem(Entry(citation, file.Items[1]));
            var stored = submission.MarkPrepared(new NibrsSubmissionFileContent(file.FileName, file.ToBytes(), file.Lines.Count), At(sentOn, 9, 0));
            submission.RecordFileDownloaded(At(sentOn, 9, 20));
            submission.RecordSent(sentOn, today, StateReference, userId, At(sentOn, 9, 30));
            db.NibrsSubmissions.Add(submission);
            db.NibrsSubmissionFiles.Add(stored!);

            var lines = NibrsSubmittedLine.ReadFile(stored!.Content);
            var narcoticsItem = submission.Items.Single(i => i.SourceId == narcotics.Id);
            var citationItem = submission.Items.Single(i => i.SourceId == citation.Id);

            // The Error Data Set: the citation's Level 7 line refused (720), and the ending record.
            var citationLine = LineOf(lines, citationItem, "7");
            var eds = Records(
                Error(month, settings.Nibrs.Ori!, citationLine, "A", citationItem.ReportNumber!, "7", "90G", "001", null, "042",
                    RejectionNumber, arrestDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture), RejectionMessage),
                Ending(month));
            var ending = Load(submission, lines, $"{settings.Nibrs.Ori}-{month:yyyyMM}-EDS.txt", eds, At(answeredOn, 10, 0));

            // The Warning Data Set: 1318 on the narcotics report's Property Segment, its seized drug equipment.
            var propertyLine = LineOf(lines, narcoticsItem, "3");
            var wds = Records(Warning(month, settings.Nibrs.Ori!, propertyLine, "I", narcoticsItem.ReportNumber!, "35B", "3", "6", "016",
                WarningNumber, "000000001", WarningMessage));
            Load(submission, lines, $"{settings.Nibrs.Ori}-{month:yyyyMM}-WDS.txt", wds, At(answeredOn, 10, 5));

            // The rest accepted with the ending record in, as the clerk does (AcceptRemainingNibrsItemsCommand): the narcotics
            // report, with its warning, reaches its report state (D14), and the submission closes.
            var acceptedAt = At(answeredOn, 10, 10);
            submission.RecordOutcome(narcoticsItem.Id, NibrsSubmissionOutcome.AcceptedWithWarnings, ending, acceptedAt);
            await NibrsSubmissionOutcomes.RecordAcceptanceAsync(
                db, submission, narcoticsItem.Id, answeredOn, today, userId, acceptedAt, CancellationToken.None);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }

        /// <summary>Loads a response as the clerk's upload does, matched to the file's lines, the citation's error rejecting it.</summary>
        private NibrsSubmissionResponse Load(
            NibrsSubmission submission, IReadOnlyList<NibrsSubmittedLine> lines, string fileName, byte[] content, DateTime atUtc)
        {
            var read = NibrsResponseReader.Read(content);
            var matches = NibrsResponseMatching.CheckAndMatch(submission, lines, read);
            if (matches.Any(m => m.Item is null))
                throw new InvalidOperationException("A line of the demo's response matched no report of its file.");

            var response = submission.RecordResponse(
                new NibrsSubmissionFileContent(fileName, content, read.LineCount), read.Kind, read.HasEndingRecord, matches.Count, 0, userId, atUtc);
            db.NibrsSubmissionResponses.Add(response);
            foreach (var match in matches)
            {
                var record = match.Record;
                db.NibrsSubmissionResults.Add(NibrsSubmissionResult.Returned(
                    submission, response, match.Item, record.Kind, record.Number!, record.SegmentLevel, record.DataElement, record.Value,
                    record.Message, record.SubmissionRecordNumber, record.IncidentNumber, record.Line, atUtc));
                // A first report's errors reject it; the state holds nothing of it, so no report state changes.
                if (record.Kind == NibrsSubmissionResultKind.Error)
                    submission.RecordOutcome(match.Item!.Id, NibrsSubmissionOutcome.Rejected, response, atUtc);
            }
            return response;
        }

        /// <summary>
        /// The narcotics incident's report as it stands, while it still fits the story: reported, nothing the check holds it
        /// for, and its report state (<see cref="DemoNibrsReports"/>) absent or accepted as it stands.
        /// </summary>
        private async Task<Built<NibrsIncidentReport>?> NarcoticsAsync()
        {
            var incident = await db.Incidents.AsNoTracking()
                .FirstOrDefaultAsync(i => i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId && i.IncidentNum == NarcoticsIncident);
            if (incident is null)
                return Skipped<NibrsIncidentReport>("the narcotics incident is not there");

            var (context, arrests, _) = await IncidentNibrsContext.BuildWithArrestsAsync(db, incident, CancellationToken.None);
            var current = NibrsReportSources.Assess(incident, context);
            if (current.Report is not NibrsIncidentReport report
                || NibrsIncidentCheck.Run(incident, context).Any(f => f.Severity == NibrsFindingSeverity.Error))
                return Skipped<NibrsIncidentReport>("the narcotics incident is not reported as it was, or the check holds it");

            var state = await db.NibrsReportStates.AsNoTracking()
                .FirstOrDefaultAsync(s => s.AgencyId == agencyId && s.SourceKind == NibrsReportSourceKind.Incident && s.SourceId == incident.Id);
            if (state is not null && (state.Status != NibrsReportStatus.Accepted || state.AcceptedFingerprint != current.Fingerprint))
                return Skipped<NibrsIncidentReport>("the narcotics report's state is no longer the one accepted");

            var contributing = arrests.ArresteesOn(incident.Id)
                .SelectMany(a => a.Apprehension.Records)
                .Select(r => new NibrsContributingRecord(NibrsReportSources.FromArrestKind(r.Kind), r.Id))
                .Distinct()
                .ToList();
            return new Built<NibrsIncidentReport>(NibrsReportSourceKind.Incident, incident.Id, incident.RecordNumber, report, contributing);
        }

        /// <summary>The open-container citation's Group B report as it stands, while it is one the state never took and the check passes.</summary>
        private async Task<Built<NibrsGroupBArrestReport>?> CitationAsync(AgencyNibrsSettings settings)
        {
            var descriptions = DemoPlaces.TextsOf(DemoDataset.CitationDescription(ContainerCitation));
            var citationId = await db.Citations.AsNoTracking()
                .Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && authors.Contains(c.CreatedBy) && descriptions.Contains(c.Description))
                .Select(c => (Guid?)c.Id)
                .FirstOrDefaultAsync();
            if (citationId is not { } id)
                return Skipped<NibrsGroupBArrestReport>("the open-container citation is not there");

            var set = await NibrsArresteeLoader.ForRecordAsync(db, jurisdictionId, NibrsArrestSourceKind.Citation, id, settings, CancellationToken.None);
            var classified = set.Containing(NibrsArrestSourceKind.Citation, id);
            var current = NibrsReportSources.AssessGroupB(classified, NibrsArrestSourceKind.Citation, id, settings);
            if (classified is null || current.Report is not NibrsGroupBArrestReport report
                || NibrsArrestCheck.Run(classified.Apprehension, classified.Report, new NibrsArrestCheckContext(settings.Ori, settings.Today(DateTime.UtcNow)))
                    .Any(f => f.Severity == NibrsFindingSeverity.Error))
                return Skipped<NibrsGroupBArrestReport>("the open-container citation is not a Group B report the check passes");
            if (await db.NibrsReportStates.AsNoTracking().AnyAsync(s => s.AgencyId == agencyId && s.SourceId == id))
                return Skipped<NibrsGroupBArrestReport>("the open-container citation's report has a state");

            var own = classified.Apprehension.Records.Single(r => r.Kind == NibrsArrestSourceKind.Citation && r.Id == id);
            var contributing = classified.Apprehension.Records
                .Where(r => !(r.Kind == NibrsArrestSourceKind.Citation && r.Id == id))
                .Select(r => new NibrsContributingRecord(NibrsReportSources.FromArrestKind(r.Kind), r.Id))
                .Distinct()
                .ToList();
            return new Built<NibrsGroupBArrestReport>(NibrsReportSourceKind.Citation, id, own.RecordNumber, report, contributing);
        }

        private Built<T>? Skipped<T>(string why) where T : INibrsReport
        {
            logger.LogInformation("Demo dataset: the first NIBRS submission is not seeded: {Why}.", why);
            return null;
        }
    }

    /// <summary>A report as the preparation builds it: its record, the report, and the arrests and citations behind it.</summary>
    private sealed record Built<T>(NibrsReportSourceKind Kind, Guid Id, long RecordNumber, T Report, IReadOnlyList<NibrsContributingRecord> Contributing)
        where T : INibrsReport;

    /// <summary>The first line of <paramref name="item"/>'s report at <paramref name="level"/>: what a response's record number names.</summary>
    private static int LineOf(IReadOnlyList<NibrsSubmittedLine> lines, NibrsSubmissionItem item, string level)
    {
        for (var line = item.FirstLine!.Value; line <= item.LastLine!.Value; line++)
        {
            if (lines[line - 1].Level == level)
                return line;
        }
        throw new InvalidOperationException($"The report written holds no Level {level} line.");
    }

    private static string Error(
        DateOnly month, string ori, int line, string action, string number, string level, string offense, string? person, string? lossType,
        string dataElement, string error, string value, string message)
    {
        var record = Blank(Eds.Layout.Length);
        Put(record, Eds.Year, month.Year.ToString("0000", CultureInfo.InvariantCulture));
        Put(record, Eds.Month, month.Month.ToString("00", CultureInfo.InvariantCulture));
        Put(record, Eds.SubmissionRecordNumber, line.ToString("0000000", CultureInfo.InvariantCulture));
        Put(record, Eds.ActionType, action);
        Put(record, Eds.Ori, ori);
        Put(record, Eds.IncidentNumber, number);
        Put(record, Eds.SegmentLevel, level);
        Put(record, Eds.OffenseCode, offense);
        Put(record, Eds.PersonSequenceNumber, person);
        Put(record, Eds.PropertyLossType, lossType);
        Put(record, Eds.DataElement, dataElement);
        Put(record, Eds.ErrorNumber, error);
        Put(record, Eds.ValueInError, value);
        Put(record, Eds.Message, message);
        return record.ToString();
    }

    private static string Ending(DateOnly month)
    {
        var record = Blank(Eds.Layout.Length);
        Put(record, Eds.Year, month.Year.ToString("0000", CultureInfo.InvariantCulture));
        Put(record, Eds.Month, month.Month.ToString("00", CultureInfo.InvariantCulture));
        Put(record, Eds.Ori, NibrsResponseLayouts.EndingRecordOri);
        return record.ToString();
    }

    private static string Warning(
        DateOnly month, string ori, int line, string action, string number, string offense, string level, string? lossType,
        string dataElement, string violation, string value, string message)
    {
        var record = Blank(Wds.Layout.Length);
        Put(record, Wds.Year, month.Year.ToString("0000", CultureInfo.InvariantCulture));
        Put(record, Wds.Month, month.Month.ToString("00", CultureInfo.InvariantCulture));
        Put(record, Wds.SubmissionRecordNumber, line.ToString("0000000", CultureInfo.InvariantCulture));
        Put(record, Wds.ActionType, action);
        Put(record, Wds.Ori, ori);
        Put(record, Wds.IncidentNumber, number);
        Put(record, Wds.OffenseCode, offense);
        Put(record, Wds.SegmentLevel, level);
        Put(record, Wds.PropertyLossType, lossType);
        Put(record, Wds.DataElement, dataElement);
        Put(record, Wds.ViolationNumber, violation);
        Put(record, Wds.ValueInViolation, value);
        Put(record, Wds.Message, message);
        return record.ToString();
    }

    private static StringBuilder Blank(int length) => new(new string(' ', length));

    private static void Put(StringBuilder record, NibrsField field, string? value)
    {
        for (var i = 0; value is not null && i < value.Length && i < field.Length; i++)
            record[field.Start - 1 + i] = value[i];
    }

    /// <summary>The records as a response file: ASCII, one per line, CR LF.</summary>
    private static byte[] Records(params string[] records) =>
        Encoding.ASCII.GetBytes(string.Concat(records.Select(r => r + NibrsFileReadings.LineEnding)));
}

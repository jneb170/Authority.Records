using System.Linq.Expressions;
using System.Text.RegularExpressions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Application.Admin.Queries.GetAuditLogs;

/// <summary>
/// The audit log's rows about the agency's monthly reports to the state (NIBRS submissions, roadmap 1.15). How many reports a submission holds is told only to
/// who holds <c>nibrs.report</c>, as its own pages tell it: to anyone else, that one is to be deleted could say that a court order took a record away, and the
/// others count records they may not open. That there is a submission, for which month, and who did what to it and when, is told to whoever reads the log.
/// </summary>
/// <remarks>
/// A row whose text says a number keeps everything but that text (<see cref="SaysHowMany"/>). Rows whose own number says it are left out
/// (<see cref="WithoutThoseToCount"/>): with their text withheld they would still be counted.
/// </remarks>
internal static partial class AuditLogStateReports
{
    /// <summary>Whether <paramref name="reader"/> is told how many reports a submission holds: <c>nibrs.report</c> at any scope, as the submission's page asks.</summary>
    public static bool MayBeToldHowMany(ICurrentUserContext? reader) => reader?.HasPermission(Permissions.NibrsReport) == true;

    /// <summary>
    /// The changes that are written once for each report: what the state answered of it, and how the state's copy stands to the record, which is what the next
    /// submission replaces or deletes (<c>StateReportRowTests</c> holds them to those there are).
    /// </summary>
    internal static readonly string[] OneForEachReport =
    [
        AuditEventTypeFormatter.FromType(typeof(NibrsSubmissionItemOutcomeDomainEvent)),
        AuditEventTypeFormatter.FromType(typeof(NibrsReportAcceptedDomainEvent)),
        AuditEventTypeFormatter.FromType(typeof(NibrsReportStateCopyRecordedDomainEvent)),
        AuditEventTypeFormatter.FromType(typeof(NibrsReportDeletedDomainEvent)),
        AuditEventTypeFormatter.FromType(typeof(NibrsReportStatusChangedDomainEvent)),
    ];

    /// <summary>The requests that record the state's answer of one report by hand: each has a row of its own beside the change's, for the record it showed.</summary>
    internal static readonly string[] ForOneReport = [nameof(RecordNibrsSubmissionOutcomeCommand), nameof(RecordNibrsStateCopyCommand)];

    /// <summary>
    /// The requests that record by hand, outside a submission, what the state did with one report. One is refused while the report is in a submission the state
    /// has not answered, and its row names the record: why it was refused says which submission the record is in (<see cref="SaysWhyRefused"/>).
    /// </summary>
    internal static readonly string[] ByHandOfOneReport = [nameof(RecordNibrsAcceptanceCommand), nameof(RecordNibrsDeletionCommand)];

    /// <summary>
    /// The requests for many reports at once that have a row of their own only when they changed none, since the change's row says the rest: that there is such a
    /// row would say that none could be accepted, or that none of those the state has differs from its record.
    /// </summary>
    internal static readonly string[] OnlyWhenNoneChanged = [nameof(AcceptRemainingNibrsItemsCommand), nameof(RecheckNibrsReportsCommand)];

    /// <summary>
    /// The lists of a submission's reports, of those waiting for one, and of the lines the state answered that match none. Such a list has a row for each page
    /// that was looked at, filed under the first report on the page where the list is one of reports, and under nothing when the page was empty: the rows of a long list are told from
    /// those of a short one with no word of their text.
    /// </summary>
    internal static readonly string[] ListsOfReports =
        [nameof(GetNibrsSubmissionItemsQuery), nameof(GetNibrsSubmissionResultsQuery), nameof(GetNibrsWorkQueueQuery), nameof(GetNibrsSubmittedQueueQuery)];

    /// <summary>
    /// The requests whose row says how many reports there were: <see cref="ListsOfReports"/>, a submission's file and the state's answers, and a month asked for
    /// with reports added by name (<c>StateReportRowTests</c> holds them to those there are). Such a request's second row, of the restricted records it opened,
    /// says how many of those there were and is filed under one of them (<see cref="FiledUnderAReport"/>). No number of a record in it finds such a request's
    /// rows either: trying every number would count them.
    /// </summary>
    internal static readonly string[] OfManyReports =
        [.. ListsOfReports, nameof(GetNibrsSubmissionFileQuery), nameof(GetNibrsSubmissionResponseQuery), nameof(PrepareNibrsSubmissionCommand)];

    /// <summary>The one change of a submission that says nothing of what it holds: that it was discarded, and whether its file had been taken out.</summary>
    private static readonly string Discarded = AuditEventTypeFormatter.FromType(typeof(NibrsSubmissionDiscardedDomainEvent));

    /// <summary>
    /// A row whose text says how many reports there were, or why a submission could not be made: every change of a submission but <see cref="Discarded"/>, a
    /// month asked for among them (with a zero report, it has none), and the rows of <see cref="OfManyReports"/>. One that was refused showed no report and
    /// counts none, but for a month asked for with reports added by name, or with an earlier submission's: it counts what was named.
    /// </summary>
    public static readonly Expression<Func<AuditLogReadModel, bool>> SaysHowMany = x =>
        (x.RecordType == AuditSubjects.NibrsSubmission && x.Category == AuditCategories.Change && x.EventType != Discarded)
        || (x.RequestName != null && OfManyReports.Contains(x.RequestName)
            && (x.Outcome == AuditOutcomes.Succeeded || (x.RequestName == nameof(PrepareNibrsSubmissionCommand) && x.AggregateId != Guid.Empty)));

    /// <summary>
    /// A row of <see cref="OfManyReports"/> that is filed under one of the reports, not under the submission: of the restricted records that a file taken out
    /// opened, or of a month asked for with reports added by name. The record it names is a report, and the rows beside it say of which month's submission.
    /// </summary>
    private static readonly Expression<Func<AuditLogReadModel, bool>> UnderAReport = x =>
        x.RequestName != null && OfManyReports.Contains(x.RequestName) && x.RecordType != AuditSubjects.NibrsSubmission;

    private static readonly Func<AuditLogReadModel, bool> IsUnderAReport = UnderAReport.Compile();

    private static readonly Func<AuditLogReadModel, bool> SaysHowManyOf = SaysHowMany.Compile();

    private static readonly string[] NotListed = [.. ForOneReport, .. ListsOfReports, .. OnlyWhenNoneChanged];

    /// <summary>
    /// <paramref name="query"/> without the rows that say by their own number how many reports there were: those written once for each report, those of
    /// <see cref="ListsOfReports"/>, and those there are <see cref="OnlyWhenNoneChanged"/>. A refused attempt at any stays.
    /// </summary>
    public static IQueryable<AuditLogReadModel> WithoutThoseToCount(IQueryable<AuditLogReadModel> query) =>
        query.Where(x => !OneForEachReport.Contains(x.EventType)
                         && !(NotListed.Contains(x.EventType) && x.Outcome == AuditOutcomes.Succeeded));

    /// <summary>
    /// <paramref name="query"/> without the rows whose text is withheld (<see cref="SaysHowMany"/>), for a search of the text; with
    /// <paramref name="ofThePayload"/>, for one of the payload too, without those whose payload alone is (<see cref="SaysWhyRefused"/>).
    /// </summary>
    public static IQueryable<AuditLogReadModel> WithoutThoseWithheld(IQueryable<AuditLogReadModel> query, bool ofThePayload)
    {
        query = query.Where(Not(SaysHowMany));
        return ofThePayload ? query.Where(Not(WhyRefused)) : query;
    }

    /// <summary><paramref name="query"/> without the rows filed under one of the reports (<see cref="FiledUnderAReport"/>), for a search by a record's number.</summary>
    public static IQueryable<AuditLogReadModel> WithoutThoseFiledUnderAReport(IQueryable<AuditLogReadModel> query) => query.Where(Not(UnderAReport));

    /// <summary>Whether <paramref name="row"/> is filed under one of the reports, whose number is not shown: it would say that the record is in the month's file.</summary>
    public static bool FiledUnderAReport(AuditLogReadModel row) => IsUnderAReport(row);

    private static Expression<Func<AuditLogReadModel, bool>> Not(Expression<Func<AuditLogReadModel, bool>> rows) =>
        Expression.Lambda<Func<AuditLogReadModel, bool>>(Expression.Not(rows.Body), rows.Parameters);

    /// <summary>
    /// What stands for the text of <paramref name="row"/>, null when it may be shown: of a change, the submission's number and its month, and no more. Such a
    /// row's version is not shown either, which goes up by one with each report the state answered.
    /// </summary>
    public static string? InPlaceOfTheText(AuditLogReadModel row)
    {
        if (!SaysHowManyOf(row))
            return null;
        return row.Category == AuditCategories.Change && WhichSubmission().Match(row.Message) is { Success: true } which
            ? $"{which.Value}. {WithheldMessage}"
            : WithheldMessage;
    }

    /// <summary>
    /// Whether <paramref name="row"/> is of something refused to a submission or to one of the reports, or of a refused look at them, whose payload may say why
    /// by its code: that every report in it is held, that one is held for a court order, that the state's answer has errors in it, or that the record is in a
    /// submission the state has not answered (<see cref="ByHandOfOneReport"/>). That it was refused is told, as the row's outcome.
    /// </summary>
    public static bool SaysWhyRefused(AuditLogReadModel row) => IsWhyRefused(row);

    private static readonly Expression<Func<AuditLogReadModel, bool>> WhyRefused = x =>
        x.Category != AuditCategories.Change && x.Outcome != AuditOutcomes.Succeeded
        && (x.RecordType == AuditSubjects.NibrsSubmission
            || (x.RequestName != null && (OfManyReports.Contains(x.RequestName) || ByHandOfOneReport.Contains(x.RequestName))));

    private static readonly Func<AuditLogReadModel, bool> IsWhyRefused = WhyRefused.Compile();

    /// <summary>The text shown instead of such a row's own, after which submission it is about.</summary>
    public const string WithheldMessage =
        "How many reports to the state there were, and what else this entry says, is shown only to those who work on the reports to the state.";

    /// <summary>How the message of a submission's change begins: "NIBRS submission 2 for November 2026".</summary>
    [GeneratedRegex(@"^NIBRS submission \d+ for [A-Z][a-z]+ \d{4}\b", RegexOptions.CultureInvariant)]
    private static partial Regex WhichSubmission();
}

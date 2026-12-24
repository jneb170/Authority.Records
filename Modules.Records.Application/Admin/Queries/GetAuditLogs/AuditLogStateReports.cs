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
/// A row whose text says a number keeps everything but that text (<see cref="SaysHowMany"/>). A row that is written once for each report is left out
/// (<see cref="WithoutOneForEachReport"/>): with its text withheld it would still be counted.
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
    /// The requests whose row says how many reports there were, in its text or by the page that was asked for: the lists of a submission's reports and of those
    /// waiting for one, its file and the state's answers, and a month asked for with reports added by name (<c>StateReportRowTests</c> holds them to those
    /// there are). Such a request's second row, of the restricted records it opened, says how many of those there were.
    /// </summary>
    internal static readonly string[] OfManyReports =
    [
        nameof(GetNibrsSubmissionItemsQuery), nameof(GetNibrsSubmissionResultsQuery), nameof(GetNibrsSubmissionFileQuery), nameof(GetNibrsSubmissionResponseQuery),
        nameof(GetNibrsWorkQueueQuery), nameof(GetNibrsSubmittedQueueQuery), nameof(PrepareNibrsSubmissionCommand),
    ];

    /// <summary>The one change of a submission that says nothing of what it holds: that it was discarded, and whether its file had been taken out.</summary>
    private static readonly string Discarded = AuditEventTypeFormatter.FromType(typeof(NibrsSubmissionDiscardedDomainEvent));

    /// <summary>
    /// A row whose text says how many reports there were, or why a submission could not be made: every change of a submission but <see cref="Discarded"/>, a
    /// month asked for among them (with a zero report, it has none), and every row of <see cref="OfManyReports"/>.
    /// </summary>
    public static readonly Expression<Func<AuditLogReadModel, bool>> SaysHowMany = x =>
        (x.RecordType == AuditSubjects.NibrsSubmission && x.Category == AuditCategories.Change && x.EventType != Discarded)
        || (x.RequestName != null && OfManyReports.Contains(x.RequestName));

    private static readonly Func<AuditLogReadModel, bool> SaysHowManyOf = SaysHowMany.Compile();

    /// <summary><paramref name="query"/> without the rows that are written once for each report. A refused attempt at one stays.</summary>
    public static IQueryable<AuditLogReadModel> WithoutOneForEachReport(IQueryable<AuditLogReadModel> query) =>
        query.Where(x => !OneForEachReport.Contains(x.EventType)
                         && !(ForOneReport.Contains(x.EventType) && x.Outcome == AuditOutcomes.Succeeded));

    /// <summary><paramref name="query"/> without the rows whose text is withheld (<see cref="SaysHowMany"/>), for a search of the text.</summary>
    public static IQueryable<AuditLogReadModel> WithoutThoseSayingHowMany(IQueryable<AuditLogReadModel> query) =>
        query.Where(Expression.Lambda<Func<AuditLogReadModel, bool>>(Expression.Not(SaysHowMany.Body), SaysHowMany.Parameters));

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

    /// <summary>The text shown instead of such a row's own, after which submission it is about.</summary>
    public const string WithheldMessage =
        "How many reports to the state there were, and what else this entry says, is shown only to those who work on the reports to the state.";

    /// <summary>How the message of a submission's change begins: "NIBRS submission 2 for November 2026".</summary>
    [GeneratedRegex(@"^NIBRS submission \d+ for [A-Z][a-z]+ \d{4}\b", RegexOptions.CultureInvariant)]
    private static partial Regex WhichSubmission();
}

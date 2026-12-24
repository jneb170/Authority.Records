using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

// The agency's monthly reports to the state (NIBRS submissions, roadmap 1.15), as the interface engine's ledger and monitor tell of them (roadmap 1G.0 PR 16,
// D38). They are read where they are, and nothing of one is copied. A person carries the file to the state's own page and records that they did, so what a
// line says is what was recorded, not what a connection saw.
//
// A submission names no record here, to anyone. How many reports it holds, and that it asks the state to delete some, is told only to who holds nibrs.report,
// whom the submissions' own pages tell it: to anyone else a deletion could say that a court order took a record away.

/// <summary>How many reports a submission holds, by what it does with them and by the state's answer: the whole submission's, as its own page gives them.</summary>
/// <param name="Changed">Reports that replace one the state has.</param>
/// <param name="Deleted">Reports the state was asked to delete.</param>
/// <param name="Held">Reports that were due and kept out of the file.</param>
/// <param name="NoAnswer">Of those in the file, a zero report among them, how many the state has not answered yet.</param>
/// <param name="IsZeroReport">The file says that there was nothing to report for its month. It can replace or delete reports of other months beside that.</param>
public sealed record StateReportCountsDto(int New, int Changed, int Deleted, int Held, int NoAnswer, int Rejected, bool IsZeroReport);

/// <summary>What a line of the ledger says of a monthly report to the state.</summary>
/// <param name="Name">Its month and its number, such as "June 2026, submission 5".</param>
/// <param name="SentOn">The day it was sent, as whoever sent it recorded; null while nobody has recorded that the file, which was taken out to be sent, was.</param>
/// <param name="Standing">What became of it, in words.</param>
/// <param name="Reports">Only to who holds <c>nibrs.report</c>, who may open the submission's own page as well; null for anyone else.</param>
public sealed record InterfaceLedgerStateReportDto(string Name, DateOnly? SentOn, string Standing, StateReportCountsDto? Reports);

/// <summary>A submission as it is read for a line or for the monitor: no item of it, and none of what the state wrote.</summary>
internal sealed record StateReportRow(
    Guid Id, int Year, int Month, int Sequence, NibrsSubmissionStatus Status, string? FailureReason, DateTime? FileDownloadedAtUtc, DateOnly? SentOn, DateTime? SentAtUtc,
    int Responses, bool HasFile, int New, int Changed, int Deleted, int Held, int Accepted, int Rejected, int NoAnswer)
{
    public string Name => string.Create(CultureInfo.InvariantCulture, $"{new DateOnly(Year, Month, 1):MMMM yyyy}, submission {Sequence}");

    /// <summary>The state said something of it, in a file it returned or as recorded by hand.</summary>
    private bool IsAnswered => Status == NibrsSubmissionStatus.Closed || Responses > 0 || Accepted > 0 || Rejected > 0;

    /// <summary>As <see cref="StateReportReading.Asked"/> finds it by.</summary>
    public InterfaceLedgerOutcome Outcome =>
        Status == NibrsSubmissionStatus.Withdrawn ? InterfaceLedgerOutcome.Refused
        : IsAnswered ? InterfaceLedgerOutcome.Sent
        : InterfaceLedgerOutcome.NotConfirmed;

    public string Standing => this switch
    {
        { Status: NibrsSubmissionStatus.Withdrawn } => "It was withdrawn: the state never received it or did not process it",
        { SentAtUtc: null } => "Its file was taken out to be sent, and nobody has recorded that it was. The state may have it",
        { Status: NibrsSubmissionStatus.Closed } => "The state has answered all of it",
        { IsAnswered: true } => "The state has answered, but not all of it yet",
        _ => "It was recorded as sent, and the state has not answered yet",
    };

    /// <summary>What it holds, for a reader who may be told (<see cref="StateReportReading.MayBeToldHowMany"/>).</summary>
    public StateReportCountsDto Counts => new(New, Changed, Deleted, Held, NoAnswer, Rejected, IsZeroReport);

    /// <summary>Everything written has an outcome or waits for one; what is neither new, a replacement nor a deletion is the zero report, whether or not one was asked for.</summary>
    private bool IsZeroReport => Accepted + Rejected + NoAnswer > New + Changed + Deleted;
}

/// <summary>Reads the agency's submissions for the ledger and the monitor.</summary>
internal static class StateReportReading
{
    public const string MessageType = "Monthly report to the state (NIBRS)", SentByHand = "Monthly reports to the state, sent by hand";

    /// <summary>Who a submission is told of in numbers: whoever its own pages tell them (<c>nibrs.report</c>, held at any scope, as those pages ask).</summary>
    public static bool MayBeToldHowMany(ICurrentUserContext user) => user.HasPermission(Permissions.NibrsReport);

    public static readonly Expression<Func<NibrsSubmission, StateReportRow>> Row = s => new StateReportRow(
        s.Id, s.ReportingYear, s.ReportingMonth, s.Sequence, s.Status, s.FailureReason, s.FileDownloadedAtUtc, s.SentOn, s.SentAtUtc, s.ResponseCount, s.FileSha256 != null,
        s.NewReportCount, s.ReplacementCount, s.DeleteCount, s.HeldCount, s.AcceptedCount + s.AcceptedWithWarningsCount, s.RejectedCount, s.PendingCount);

    /// <summary>The agency's submissions.</summary>
    public static IQueryable<NibrsSubmission> Of(IApplicationDbContext db, Guid agencyId) => db.NibrsSubmissions.AsNoTracking().Where(s => s.AgencyId == agencyId);

    /// <summary>
    /// Those that left the agency, or may have: recorded as sent, withdrawn since or not; and one whose file was taken out to be sent and that nobody has
    /// recorded as sent. One discarded after that is not among them: whoever discarded it said that it was not uploaded.
    /// </summary>
    private static IQueryable<NibrsSubmission> ThatLeft(IApplicationDbContext db, Guid agencyId) =>
        Of(db, agencyId).Where(s => s.SentAtUtc != null || (s.Status == NibrsSubmissionStatus.Prepared && s.FileDownloadedAtUtc != null));

    /// <summary>
    /// Those the ledger is asked for; null when no submission can be meant, since none goes through a connection and none is held back whole. The days are those
    /// they were sent on, as recorded, and they stand in the ledger where that was recorded.
    /// </summary>
    public static IQueryable<InterfaceLedgerKey>? Asked(IApplicationDbContext db, Guid agencyId, TimeZoneInfo zone, IInterfaceLedgerFilter filter)
    {
        if (filter.Source == InterfaceLedgerSource.Connections || filter.ConnectionId is not null || filter.Reason is not null || filter.SentBefore
            || filter.Outcome == InterfaceLedgerOutcome.Withheld)
        {
            return null;
        }
        var left = ThatLeft(db, agencyId);
        // As StateReportRow.Outcome says of each.
        left = filter.Outcome switch
        {
            InterfaceLedgerOutcome.Refused => left.Where(s => s.Status == NibrsSubmissionStatus.Withdrawn),
            InterfaceLedgerOutcome.Sent => left.Where(s => s.Status == NibrsSubmissionStatus.Closed
                || (s.Status == NibrsSubmissionStatus.Sent && (s.ResponseCount > 0 || s.AcceptedCount > 0 || s.AcceptedWithWarningsCount > 0 || s.RejectedCount > 0))),
            InterfaceLedgerOutcome.NotConfirmed => left.Where(s => s.Status == NibrsSubmissionStatus.Prepared
                || (s.Status == NibrsSubmissionStatus.Sent && s.ResponseCount == 0 && s.AcceptedCount == 0 && s.AcceptedWithWarningsCount == 0 && s.RejectedCount == 0)),
            _ => left,
        };
        if (filter.From is { } from)
        {
            var start = AgencyTimeZone.DayStartUtc(from, zone);
            left = left.Where(s => s.SentOn != null ? s.SentOn >= from : s.FileDownloadedAtUtc >= start);
        }
        if (filter.To is { } to)
        {
            var end = AgencyTimeZone.DayStartUtc(to.AddDays(1), zone);
            left = left.Where(s => s.SentOn != null ? s.SentOn <= to : s.FileDownloadedAtUtc < end);
        }
        return left.Select(s => new InterfaceLedgerKey { Id = s.Id, AtUtc = (s.SentAtUtc ?? s.FileDownloadedAtUtc)!.Value, OfStateReport = true });
    }

    /// <summary>The lines of the submissions named, by id.</summary>
    public static async Task<IReadOnlyDictionary<Guid, InterfaceLedgerEntryDto>> LinesAsync(
        IApplicationDbContext db, ICurrentUserContext user, Guid agencyId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return new Dictionary<Guid, InterfaceLedgerEntryDto>();
        var howMany = MayBeToldHowMany(user);
        return (await ThatLeft(db, agencyId).Where(s => ids.Contains(s.Id)).Select(Row).ToListAsync(cancellationToken))
            .ToDictionary(s => s.Id, s => Line(s, howMany));
    }

    private static InterfaceLedgerEntryDto Line(StateReportRow s, bool howMany) => new(
        s.Id, (s.SentAtUtc ?? s.FileDownloadedAtUtc)!.Value, ConnectionId: null, ConnectionName: null, CourtOrderCopies.StateProgram, PartyOri: null,
        InterfaceDestinationKind.StateCrimeReporting, InterfaceKindLabels.Of(InterfaceDestinationKind.StateCrimeReporting), MessageType, s.Outcome,
        AuditSubjects.NibrsSubmission, RecordId: null, RecordNumber: null, RecordNotShown: false, RecordVoided: false, Reasons: [], Changes: [], Fields: [],
        ReleaseTable: null, SentBefore: false, ContentKeptUntilUtc: null, new InterfaceLedgerStateReportDto(s.Name, s.SentOn, s.Standing, howMany ? s.Counts : null));
}

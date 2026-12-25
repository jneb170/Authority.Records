using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Interfaces.Release;

/// <summary>Where a monthly report to the state stands, for the monitor: who has to do something about it next.</summary>
public enum StateReportStep
{
    /// <summary>The server is making its file.</summary>
    Preparing = 0,

    /// <summary>Its file could not be made. A person makes it again.</summary>
    NotPrepared,

    /// <summary>It has no file, since nothing was due or every report in it was kept out: a person has to put them right, or discard it.</summary>
    NothingToSend,

    /// <summary>Its file is made, and waits for a person to send it.</summary>
    ToSend,

    /// <summary>Its file was taken out to be sent, and nobody has recorded that it was.</summary>
    NotRecorded,

    /// <summary>It was sent, and the state has not answered all of it.</summary>
    AwaitingState,

    /// <summary>The state has answered every report in it.</summary>
    Answered,
}

/// <summary>One monthly report to the state, as the monitor tells of it.</summary>
/// <param name="Name">Its month and its number, such as "June 2026, submission 5".</param>
/// <param name="SentOn">The day it was sent, as whoever sent it recorded.</param>
/// <param name="FileTakenUtc">When its file was first taken out.</param>
/// <param name="Problem">Why its file could not be made. Only with <paramref name="Reports"/>.</param>
/// <param name="Reports">Only to who holds <c>nibrs.report</c>, who may open the submission's own page as well; null for anyone else.</param>
public sealed record StateReportStandingDto(
    Guid Id, string Name, StateReportStep Step, DateOnly? SentOn, DateTime? FileTakenUtc, string? Problem, StateReportCountsDto? Reports);

/// <summary>How the agency's monthly reports to the state stand.</summary>
/// <param name="Unfinished">
/// Those somebody still has to do something about, the state among them: first what the agency has not sent, then what waits for the state, each the newest first;
/// the first <see cref="GetStateReportsHandler.MostListed"/>.
/// </param>
/// <param name="MoreUnfinished">How many more there are.</param>
/// <param name="LastSent">The one that was sent last, by the day recorded, and not withdrawn; it can be among the unfinished ones too.</param>
/// <param name="PastDueMonths">The months (YYYY-MM) whose due day has passed with no report recorded as sent, the newest first.</param>
public sealed record StateReportsDto(
    IReadOnlyList<StateReportStandingDto> Unfinished, int MoreUnfinished, StateReportStandingDto? LastSent, IReadOnlyList<string> PastDueMonths);

/// <summary>
/// How the monthly reports to the state stand, for the monitor (roadmap 1G.0 PR 16, D38): read from the submissions themselves (1.15). It names no record. How
/// many reports each holds is told only to who may read the submissions (<c>nibrs.report</c>).
/// </summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetStateReportsQuery : IRequest<StateReportsDto>;

public sealed class GetStateReportsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, TimeProvider clock)
    : IRequestHandler<GetStateReportsQuery, StateReportsDto>
{
    /// <summary>The most unfinished ones that are listed. An agency works one at a time; more than a few wait only for the state.</summary>
    public const int MostListed = 5;

    public async Task<StateReportsDto> Handle(GetStateReportsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var howMany = StateReportReading.MayBeToldHowMany(currentUser);

        var unfinished = StateReportReading.Of(db, agencyId).Where(s => s.Status == NibrsSubmissionStatus.Preparing || s.Status == NibrsSubmissionStatus.Prepared
            || s.Status == NibrsSubmissionStatus.Failed || s.Status == NibrsSubmissionStatus.Sent);
        var count = await unfinished.CountAsync(cancellationToken);
        var listed = count == 0 ? [] : await unfinished.OrderBy(s => s.Status == NibrsSubmissionStatus.Sent ? 1 : 0).ThenByDescending(s => s.Sequence).Take(MostListed).Select(StateReportReading.Row).ToListAsync(cancellationToken);
        var lastSent = await StateReportReading.Of(db, agencyId)
            .Where(s => s.Status == NibrsSubmissionStatus.Sent || s.Status == NibrsSubmissionStatus.Closed)
            .OrderByDescending(s => s.SentOn).ThenByDescending(s => s.SentAtUtc).ThenByDescending(s => s.Sequence)
            .Select(StateReportReading.Row).FirstOrDefaultAsync(cancellationToken);

        var settings = await NibrsSubmissionSettings.ReadAsync(db, agencyId, cancellationToken);
        var pastDue = await NibrsPastDue.MonthsAsync(db, tenant.GetJurisdictionId(), agencyId, settings, settings.Today(clock.GetUtcNow().UtcDateTime), cancellationToken);
        return new StateReportsDto(listed.Select(Told).ToList(), count - listed.Count, lastSent is null ? null : Told(lastSent), pastDue);

        StateReportStandingDto Told(StateReportRow s) => new(
            s.Id, s.Name, StepOf(s), s.SentOn, s.FileDownloadedAtUtc, howMany ? s.FailureReason : null, howMany ? s.Counts : null);
    }

    private static StateReportStep StepOf(StateReportRow s) => s.Status switch
    {
        NibrsSubmissionStatus.Preparing => StateReportStep.Preparing,
        NibrsSubmissionStatus.Failed => StateReportStep.NotPrepared,
        NibrsSubmissionStatus.Prepared when !s.HasFile => StateReportStep.NothingToSend,
        NibrsSubmissionStatus.Prepared => s.FileDownloadedAtUtc is null ? StateReportStep.ToSend : StateReportStep.NotRecorded,
        NibrsSubmissionStatus.Sent => StateReportStep.AwaitingState,
        _ => StateReportStep.Answered,
    };
}

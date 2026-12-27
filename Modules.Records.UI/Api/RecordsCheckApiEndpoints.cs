using MediatR;
using Modules.Records.Application.Incidents.RecordsChecks;

namespace Modules.Records.UI.Api;

/// <summary>
/// Records' check of an approved incident report (post-MVP item 14, <c>Documents/specs/records-review.md</c>), under
/// <c>/api/v1/incidents</c>. The check is a row beside the report: none of these routes takes the report's lock or
/// changes the report, its review or its version. With the agency's check off the list is a 404, the other two reads answer
/// <c>on: false</c> and the three steps are refused (422 <c>records-review.off</c>).
/// </summary>
public static class RecordsCheckApiEndpoints
{
    public static void MapRecordsCheck(RouteGroupBuilder incidents)
    {
        incidents.MapGet("/records-check", ListAsync).Produces<RecordsCheckListDto>()
            .WithSummary("Approved reports for Records to check, or those sent back that are with the officer")
            .WithDescription("Needs incident.records-check. list is ToCheck (the default; oldest approval first) or WithOfficer. Only reports you can see and your "
                + "incident.records-check reaches; unitId, officerUserId and approvedDaysAgo narrow both counts. A report you wrote, submitted or approved is "
                + "listed with cannotCheckReason. A report somebody is changing right now is not to check until they finish. 404 while the agency's check is off.")
            .Produces(StatusCodes.Status404NotFound);
        incidents.MapGet("/records-check/sent-back", SentBackToMeAsync).Produces<RecordsCheckListDto>()
            .WithSummary("Your reports Records sent back for a correction, with the note")
            .WithDescription("Reports you made, are the reporting officer of, or submitted the approved version of, and may change, that Records sent back and nobody has changed or answered since.");
        incidents.MapGet("/{id:guid}/records-check", GetAsync).Produces<IncidentRecordsCheckDto>()
            .WithSummary("Where the report stands in Records' check, what is new since the last check, and what you may do")
            .WithDescription("state is NotCovered, Due, WithOfficer or Checked. basisUtc is the time of the report's latest change: send it back unchanged with a check or a send-back, and the id of last as latestStepId with every step. "
                + "Notes are given to holders of incident.records-check and to the report's officers; others see noteHidden.");
        incidents.MapPost("/{id:guid}/records-check/check", CheckAsync).Produces<IncidentRecordsCheckDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record that Records checked the report as it stands")
            .WithDescription("Needs incident.records-check. Refused (422) for the report's writers, the submitter of its approved version and its approver unless the agency allows "
                + "self-approval (records-review.own-report), when something changed after basisUtc or somebody took a step after latestStepId (records-review.changed), while somebody is changing the report "
                + "(records-review.being-changed), and when it is already checked (records-review.checked). Checking a report that is with the officer takes the request back.");
        incidents.MapPost("/{id:guid}/records-check/send-back", SendBackAsync).Produces<IncidentRecordsCheckDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Send the report back to its officer for a correction, with a note; the report stays approved")
            .WithDescription("Needs incident.records-check. The note is required. The same refusals as a check, and records-review.with-officer when it is already with the officer.");
        incidents.MapPost("/{id:guid}/records-check/answer", AnswerAsync).Produces<IncidentRecordsCheckDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Answer Records on a report sent back: NothingToChange or Fixed, with a few words")
            .WithDescription("By the report's reporting officer, its creator or whoever submitted its approved version, who needs incident.write. latestStepId is the send-back it answers: refused (422 records-review.changed) when Records sent the report back again since. "
                + "The report returns to Records' list.");
    }

    private static async Task<IResult> ListAsync([AsParameters] RecordsCheckListParameters parameters, ISender sender, CancellationToken ct)
    {
        var list = await sender.Send(new GetReportsForRecordsCheckQuery(
            parameters.List ?? RecordsCheckLists.ToCheck, parameters.UnitId, parameters.OfficerUserId, parameters.ApprovedDaysAgo,
            parameters.Page ?? 1, parameters.PageSize ?? 25), ct);
        // Off means off: the page of an agency that does not have Records check reports is not there.
        return list.On
            ? TypedResults.Ok(list)
            : ApiProblems.Problem(StatusCodes.Status404NotFound, ApiProblems.NotFoundCode, "Not found",
                "Your agency does not have Records check approved reports.");
    }

    private static Task<RecordsCheckListDto> SentBackToMeAsync([AsParameters] ReviewQueueParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetReportsSentBackByRecordsToMeQuery(parameters.Page ?? 1, parameters.PageSize ?? 25), ct);

    private static Task<IncidentRecordsCheckDto> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        sender.Send(new GetIncidentRecordsCheckQuery(id), ct);

    private static Task<IResult> CheckAsync(Guid id, RecordsCheckRequest request, ISender sender, CancellationToken ct) =>
        StepAsync(new CheckIncidentForRecordsCommand(id, request.BasisUtc ?? default, request.LatestStepId), id, sender, ct);

    private static Task<IResult> SendBackAsync(Guid id, RecordsSendBackRequest request, ISender sender, CancellationToken ct) =>
        StepAsync(new SendIncidentBackFromRecordsCommand(id, request.BasisUtc ?? default, request.Note ?? string.Empty, request.LatestStepId), id, sender, ct);

    private static Task<IResult> AnswerAsync(Guid id, RecordsCheckAnswerRequest request, ISender sender, CancellationToken ct) =>
        StepAsync(new AnswerRecordsCheckCommand(id, request.Answer ?? string.Empty, request.Note ?? string.Empty, request.LatestStepId), id, sender, ct);

    /// <summary>A step, then the check read back (204 for a role that may take the step but not read the report).</summary>
    private static async Task<IResult> StepAsync(IRequest step, Guid id, ISender sender, CancellationToken ct)
    {
        await sender.Send(step, ct);
        return await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetIncidentRecordsCheckQuery(id), ct)) is { } check
            ? TypedResults.Ok(check)
            : TypedResults.NoContent();
    }
}

/// <summary>Which of Records' two lists, narrowed by unit, officer and age.</summary>
public sealed record RecordsCheckListParameters(
    string? List = null, Guid? UnitId = null, Guid? OfficerUserId = null, int? ApprovedDaysAgo = null, int? Page = null, int? PageSize = null);

/// <summary>
/// "Records checked": <c>basisUtc</c> is the value the report's records check gave when it was read, sent back unchanged,
/// and <c>latestStepId</c> the id of its <c>last</c> step (null when it has none), so a check made on an older reading is
/// refused (<c>records-review.changed</c>).
/// </summary>
public sealed record RecordsCheckRequest(DateTime? BasisUtc, Guid? LatestStepId);

/// <summary>"Send back for a correction": the basis and the latest step as for a check, and the note the officer is shown (required, 2,000).</summary>
public sealed record RecordsSendBackRequest(DateTime? BasisUtc, Guid? LatestStepId, string? Note);

/// <summary>
/// The officer's answer to a report sent back: <c>NothingToChange</c> or <c>Fixed</c>, with a few words, and the id of the
/// step it answers (the read's <c>last</c>).
/// </summary>
public sealed record RecordsCheckAnswerRequest(Guid? LatestStepId, string? Answer, string? Note);

using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.RecordsChecks;

/// <summary>
/// Where one incident report stands in Records' check after approval (post-MVP item 14): the plain mark, what is new since
/// the last check, the rows so far and what the current user may do. With the check off it answers <c>On: false</c> and
/// nothing else, rows made while it was on included. The notes are given only to those who act on them: holders of
/// <c>incident.records-check</c> and the people a report sent back goes to; other readers see that a step happened, by whom
/// and when.
/// </summary>
[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record GetIncidentRecordsCheckQuery(Guid IncidentId) : IRequest<IncidentRecordsCheckDto>;

/// <param name="On">The agency has Records check approved reports. False: every other member is empty.</param>
/// <param name="State">One of <c>RecordsCheckStates</c>: NotCovered, Due, WithOfficer, Checked.</param>
/// <param name="BasisUtc">The time of the report's latest change: send it back unchanged with a check or a send-back, and
/// the id of <paramref name="Last"/> with every step, so the server can refuse one made on an older reading
/// (<c>records-review.changed</c>).</param>
/// <param name="BeingChanged">Somebody is changing the report now, so it cannot be checked until they finish.</param>
/// <param name="BeingCorrected">Records sent the report back and it was taken back for the correction (reopened, or changed
/// where that needs approval again), so it is not approved now and the check does not cover it: the note still says what to
/// correct, and the report returns to Records once it is approved again.</param>
/// <param name="Last">The latest step, if any.</param>
/// <param name="NewSinceLast">What changed on the report since the latest step looked at it, oldest first; every change when there is no step.</param>
/// <param name="History">Every step, newest first.</param>
public sealed record IncidentRecordsCheckDto(
    Guid IncidentId,
    bool On,
    string State,
    DateTime? BasisUtc,
    bool BeingChanged,
    bool BeingCorrected,
    RecordsCheckEntryDto? Last,
    IReadOnlyList<RecordsCheckChangeDto> NewSinceLast,
    IReadOnlyList<RecordsCheckEntryDto> History,
    RecordsCheckActionsDto Actions)
{
    public static IncidentRecordsCheckDto Off(Guid incidentId) => new(
        incidentId, false, RecordsCheckStates.NotCovered, null, false, false, null, [], [],
        new RecordsCheckActionsDto(false, null, false, null, false, null, null));
}

/// <summary>One step of the check: Records checked the report or sent it back, or the officer answered.</summary>
/// <param name="Note">Null when the viewer may not read it, or there is none.</param>
public sealed record RecordsCheckEntryDto(
    Guid Id,
    string Outcome,
    string OutcomeLabel,
    string? Answer,
    string? AnswerLabel,
    Guid ByUserId,
    string? ByName,
    DateTime AtUtc,
    string? Note,
    bool NoteHidden);

/// <summary>A change to the report that the check counts.</summary>
/// <param name="Kind">Approved, SupplementApproved, SupplementAdded, SupplementChanged or Amended.</param>
/// <param name="Reason">An amendment's reason; null for the other kinds.</param>
public sealed record RecordsCheckChangeDto(string Kind, DateTime AtUtc, Guid? ByUserId, string? ByName, string? Reason);

/// <summary>What the current user may do now, each with the reason when not (null when allowed, or when it is not theirs to do at all).</summary>
/// <param name="HowToCorrect">For the officer of a report sent back: how such a report is corrected.</param>
public sealed record RecordsCheckActionsDto(
    bool CanCheck, string? CannotCheckReason,
    bool CanSendBack, string? CannotSendBackReason,
    bool CanAnswer, string? CannotAnswerReason,
    string? HowToCorrect);

public sealed class GetIncidentRecordsCheckValidator : AbstractValidator<GetIncidentRecordsCheckQuery>
{
    public GetIncidentRecordsCheckValidator() => RuleFor(x => x.IncidentId).NotEmpty();
}

public sealed class GetIncidentRecordsCheckHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser,
    IModificationContext modificationContext,
    IUserLookupService users,
    TimeProvider? clock = null)
    : IRequestHandler<GetIncidentRecordsCheckQuery, IncidentRecordsCheckDto>
{
    public async Task<IncidentRecordsCheckDto> Handle(GetIncidentRecordsCheckQuery request, CancellationToken cancellationToken)
    {
        var incident = await RecordsCheckSteps.LoadAsync(db, tenantProvider, request.IncidentId, cancellationToken);
        var terms = await RecordsCheckDue.TermsAsync(db, incident.AgencyId, clock ?? TimeProvider.System, cancellationToken);
        // Off means off: no mark, no step and no button, though the rows are kept.
        if (!terms.On)
            return IncidentRecordsCheckDto.Off(incident.Id);

        var me = modificationContext.UserId;
        var reading = await RecordsCheckDue.ReadAsync(db, incident, terms, cancellationToken);
        var officers = await RecordsCheckDue.OfficersAsync(db, incident, cancellationToken);
        // incident.records-check at a scope that covers the report (roadmap 1.3, PR 5), as the commands check it.
        var mayCheck = await RecordScopeCheck.HoldsForAsync(
            db, currentUser, Permissions.IncidentRecordsCheck, RecordTarget.Incident(incident.Id), cancellationToken);
        var mayWrite = await RecordScopeCheck.HoldsForAsync(
            db, currentUser, Permissions.IncidentWrite, RecordTarget.Incident(incident.Id), cancellationToken);
        var isOfficer = officers.Contains(me);
        // The notes go to whoever may check this report (the permission at a scope that covers it) and to its officers.
        var mayReadNotes = mayCheck || isOfficer;

        var refusal = RecordsCheckSteps.Refusal(terms, reading, out _);
        var own = mayCheck && refusal is null
            ? await RecordsCheckDue.CannotCheckReasonAsync(db, incident, me, cancellationToken)
            : null;
        string? cannotCheck =
            !mayCheck ? "You can't check reports for Records."
            : refusal ?? (reading.State == RecordsCheckStates.Checked
                ? "Records has already checked this report, and nothing has changed since."
                : own);
        string? cannotSendBack =
            !mayCheck ? "You can't check reports for Records."
            : refusal ?? (reading.State == RecordsCheckStates.WithOfficer
                ? "This report is already with the officer for a correction."
                : own);
        string? cannotAnswer =
            reading.State != RecordsCheckStates.WithOfficer ? "Records is not waiting for an answer on this report."
            : !isOfficer ? "Only the report's officer, its creator or whoever submitted it answers Records."
            : !mayWrite ? "You can't change incident reports."
            : null;
        var actions = new RecordsCheckActionsDto(
            CanCheck: cannotCheck is null, CannotCheckReason: mayCheck ? cannotCheck : null,
            CanSendBack: cannotSendBack is null, CannotSendBackReason: mayCheck ? cannotSendBack : null,
            CanAnswer: cannotAnswer is null,
            CannotAnswerReason: reading.State == RecordsCheckStates.WithOfficer && isOfficer ? cannotAnswer : null,
            HowToCorrect: reading.State == RecordsCheckStates.WithOfficer && isOfficer
                ? (incident.Status == RecordStatus.Closed
                      ? "This report is closed: write a supplement, or ask for it to be reopened and correct it."
                      : "Modify the report and say why, or write a supplement.")
                  + " It then returns to Records by itself, once approved where that needs approval."
                : null);
        // Taken back for the correction, the report is not approved and so not covered; whoever corrects it still needs the note.
        var beingCorrected = reading.State == RecordsCheckStates.NotCovered
                             && reading.Last?.Outcome == RecordsCheckOutcomes.SentBack
                             && ReviewStatuses.AwaitsApproval(incident.ReviewStatus)
                             && incident.Status is RecordStatus.Draft or RecordStatus.Open;

        var newSince = reading.State == RecordsCheckStates.NotCovered ? [] : reading.NewSinceLast;
        var userIds = reading.Rows.Select(r => r.ByUserId)
            .Concat(newSince.Where(c => c.ByUserId.HasValue).Select(c => c.ByUserId!.Value))
            .Where(id => id != Guid.Empty).Distinct().ToList();
        // Names only, of users in the jurisdiction: never the e-mail address a user without a name falls back to.
        var names = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await users.GetNamesInJurisdictionAsync(userIds, incident.JurisdictionId, cancellationToken);
        string? NameOf(Guid? id) => id is { } key && names.TryGetValue(key, out var n) ? n : null;

        // Victim pseudonyms (roadmap 1.27): the notes and amendment reasons as the caller may see them, as review comments are.
        var screen = (await ScreenPseudonyms.LoadAsync(db, currentUser, [incident.Id], cancellationToken)).For(incident.Id);
        RecordsCheckEntryDto Entry(Domain.Entities.IncidentRecordsCheck r) => new(
            r.Id, r.Outcome, RecordsCheckOutcomes.Label(r.Outcome), r.Answer, r.Answer is null ? null : RecordsCheckAnswers.Label(r.Answer),
            r.ByUserId, NameOf(r.ByUserId), r.AtUtc,
            mayReadNotes ? screen.Text(r.Note) : null,
            NoteHidden: !mayReadNotes && r.Note is not null);

        return new IncidentRecordsCheckDto(
            incident.Id,
            On: true,
            reading.State,
            reading.State == RecordsCheckStates.NotCovered ? null : reading.LatestChangeUtc,
            reading.BeingChanged,
            beingCorrected,
            reading.Last is null ? null : Entry(reading.Last),
            [.. newSince.Select(c => new RecordsCheckChangeDto(c.Kind, c.AtUtc, c.ByUserId, NameOf(c.ByUserId), screen.Text(c.Reason)))],
            [.. reading.Rows.OrderByDescending(r => r.StepNumber).Select(Entry)],
            actions);
    }
}

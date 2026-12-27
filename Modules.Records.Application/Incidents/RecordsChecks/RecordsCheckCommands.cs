using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.RecordsChecks;

// Records' own check of an approved incident report (post-MVP item 14, Documents/specs/records-review.md). Each command
// adds one row beside the report and changes nothing on it: the incident is read, never tracked, so its review state,
// lock, version, amendments and contributors are the same before and after.

/// <summary>
/// Records checked the report as it stood at <paramref name="BasisUtc"/>, the time of its latest change the screen showed
/// (decision 4), <paramref name="LatestStepId"/> being the latest step it showed (null for none). Refused with
/// <c>records-review.changed</c> when something newer is on the report or somebody took a step since, so nobody checks what
/// they did not see or undoes a colleague's send-back without knowing of it. Also takes back a request for a correction: a
/// report that is with the officer may be checked.
/// </summary>
[RequiresPermission(Permissions.IncidentRecordsCheck)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record CheckIncidentForRecordsCommand(Guid IncidentId, DateTime BasisUtc, Guid? LatestStepId = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

/// <summary>
/// Records sends the report back to its officer with what to correct (decision 5). The report stays approved; it leaves
/// Records' list until it changes or the officer answers. The basis and the latest step as for a check.
/// </summary>
[RequiresPermission(Permissions.IncidentRecordsCheck)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record SendIncidentBackFromRecordsCommand(
    Guid IncidentId,
    DateTime BasisUtc,
    // Typed by the user: kept on the row, shown to the officer and to Records.
    [property: AuditRedact(AuditMask.FreeText)] string Note,
    Guid? LatestStepId = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

/// <summary>
/// The officer answers a report Records sent back (decision 5): <paramref name="Answer"/> is "NothingToChange" or "Fixed",
/// with a few words. Only one of the people it was sent to, with <c>incident.write</c> over the report. It returns the
/// report to Records' list. <paramref name="LatestStepId"/> is the send-back they read: an answer to an earlier note is
/// refused with <c>records-review.changed</c>.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record AnswerRecordsCheckCommand(
    Guid IncidentId,
    [property: AuditKeep] string Answer,
    // Typed by the user: kept on the row, shown to Records and to the report's officers.
    [property: AuditRedact(AuditMask.FreeText)] string Note,
    Guid? LatestStepId = null) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class CheckIncidentForRecordsValidator : AbstractValidator<CheckIncidentForRecordsCommand>
{
    public CheckIncidentForRecordsValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.BasisUtc).NotEmpty().WithMessage("Read the report again before you mark it as checked.");
    }
}

public sealed class SendIncidentBackFromRecordsValidator : AbstractValidator<SendIncidentBackFromRecordsCommand>
{
    public SendIncidentBackFromRecordsValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.BasisUtc).NotEmpty().WithMessage("Read the report again before you send it back.");
        RuleFor(x => x.Note)
            .Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("Say what the officer must correct.")
            .Must(n => n is null || n.Trim().Length <= RecordsCheckOutcomes.MaxNoteLength)
                .WithMessage($"The note can't be longer than {RecordsCheckOutcomes.MaxNoteLength} characters.");
    }
}

public sealed class AnswerRecordsCheckValidator : AbstractValidator<AnswerRecordsCheckCommand>
{
    public AnswerRecordsCheckValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.Answer)
            .Must(a => a is not null && RecordsCheckAnswers.All.Contains(a)).WithMessage("Answer \"Nothing to change\" or \"Fixed\".");
        RuleFor(x => x.Note)
            .Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("Add a few words for Records.")
            .Must(n => n is null || n.Trim().Length <= RecordsCheckOutcomes.MaxNoteLength)
                .WithMessage($"The note can't be longer than {RecordsCheckOutcomes.MaxNoteLength} characters.");
    }
}

/// <summary>What the three commands share: the report as the user may see it, and the check's refusals.</summary>
internal static class RecordsCheckSteps
{
    /// <summary>The incident in the user's jurisdiction, never tracked, or not found. The query filters keep out what the user may not see.</summary>
    public static async Task<Incident> LoadAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, Guid incidentId, CancellationToken cancellationToken)
        => await db.Incidents.AsNoTracking()
               .FirstOrDefaultAsync(i => i.Id == incidentId && i.JurisdictionId == tenantProvider.GetJurisdictionId(), cancellationToken)
           ?? throw new InvalidOperationException("Incident not found.");

    /// <summary>
    /// Why Records can't act on the report now, apart from who is asking: the check is off or does not cover the report, or
    /// somebody is changing it, or it changed since the screen read it.
    /// </summary>
    public static string? Refusal(RecordsCheckDue.Terms terms, RecordsCheckReading reading, out string code)
    {
        code = string.Empty;
        if (!terms.On)
        {
            code = "records-review.off";
            return "This agency doesn't have Records check approved reports.";
        }
        if (reading.State == RecordsCheckStates.NotCovered)
        {
            code = "records-review.not-covered";
            return "Records checks only approved reports that are open or closed, approved since the check was switched on.";
        }
        if (reading.BeingChanged)
        {
            code = "records-review.being-changed";
            return "Somebody is changing this report now. Check it once they have finished.";
        }
        return null;
    }

    public static void EnsureUnchangedSince(DateTime basisUtc, Guid? latestStepId, RecordsCheckReading reading)
    {
        // The read's own value, sent back unchanged: a later one was never shown by any read, so it is refused as well and
        // nobody checks a report over changes their screen did not show by sending a time of their own.
        if (reading.LatestChangeUtc != basisUtc)
            throw new DomainException(ChangedCode, "This report changed since you opened it. Read what is new, then check it.");
        // A step moves nothing on the report, so the basis alone would let a check from an older page undo a colleague's
        // send-back, or pass over the officer's answer.
        if (reading.Last?.Id != latestStepId)
            throw new DomainException(ChangedCode, StepTaken);
    }

    /// <summary>
    /// Adds the step. Somebody who took one between this handler's read and its save has the number this one wants: the
    /// unique index refuses it, and it is answered as a step taken since the page was read, so of a check and a send-back
    /// made at the same moment the second never overrides the first unseen.
    /// </summary>
    public static async Task SaveAsync(IApplicationDbContext db, IncidentRecordsCheck step, CancellationToken cancellationToken)
    {
        db.IncidentRecordsChecks.Add(step);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            if (await db.IncidentRecordsChecks.AsNoTracking().AnyAsync(
                    c => c.IncidentId == step.IncidentId && c.StepNumber == step.StepNumber && c.Id != step.Id, cancellationToken))
                throw new DomainException(ChangedCode, StepTaken, ex);
            throw;
        }
    }

    public const string ChangedCode = "records-review.changed";
    private const string StepTaken = "Somebody sent this report back, checked it or answered since you opened it. Read the latest step, then decide.";
}

public sealed class CheckIncidentForRecordsHandler(
    IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext, TimeProvider? clock = null)
    : IRequestHandler<CheckIncidentForRecordsCommand>
{
    public async Task Handle(CheckIncidentForRecordsCommand request, CancellationToken cancellationToken)
    {
        var incident = await RecordsCheckSteps.LoadAsync(db, tenantProvider, request.IncidentId, cancellationToken);
        var terms = await RecordsCheckDue.TermsAsync(db, incident.AgencyId, clock ?? TimeProvider.System, cancellationToken);
        var reading = await RecordsCheckDue.ReadAsync(db, incident, terms, cancellationToken);
        if (RecordsCheckSteps.Refusal(terms, reading, out var code) is { } refusal)
            throw new DomainException(code, refusal);
        if (reading.State == RecordsCheckStates.Checked)
            throw new DomainException("records-review.checked", "Records has already checked this report, and nothing has changed since.");
        if (await RecordsCheckDue.CannotCheckReasonAsync(db, incident, modificationContext.UserId, cancellationToken) is { } own)
            throw new DomainException("records-review.own-report", own);
        RecordsCheckSteps.EnsureUnchangedSince(request.BasisUtc, request.LatestStepId, reading);

        await RecordsCheckSteps.SaveAsync(db, IncidentRecordsCheck.Checked(
            incident, reading.Last, modificationContext.UserId, terms.UtcNow, reading.LatestChangeUtc!.Value), cancellationToken);
    }
}

public sealed class SendIncidentBackFromRecordsHandler(
    IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext, TimeProvider? clock = null)
    : IRequestHandler<SendIncidentBackFromRecordsCommand>
{
    public async Task Handle(SendIncidentBackFromRecordsCommand request, CancellationToken cancellationToken)
    {
        var incident = await RecordsCheckSteps.LoadAsync(db, tenantProvider, request.IncidentId, cancellationToken);
        var terms = await RecordsCheckDue.TermsAsync(db, incident.AgencyId, clock ?? TimeProvider.System, cancellationToken);
        var reading = await RecordsCheckDue.ReadAsync(db, incident, terms, cancellationToken);
        if (RecordsCheckSteps.Refusal(terms, reading, out var code) is { } refusal)
            throw new DomainException(code, refusal);
        // A report already checked may still be sent back: Records found the mistake later.
        if (reading.State == RecordsCheckStates.WithOfficer)
            throw new DomainException("records-review.with-officer", "This report is already with the officer for a correction.");
        if (await RecordsCheckDue.CannotCheckReasonAsync(db, incident, modificationContext.UserId, cancellationToken) is { } own)
            throw new DomainException("records-review.own-report", own);
        RecordsCheckSteps.EnsureUnchangedSince(request.BasisUtc, request.LatestStepId, reading);

        await RecordsCheckSteps.SaveAsync(db, IncidentRecordsCheck.SentBack(
            incident, reading.Last, modificationContext.UserId, terms.UtcNow, reading.LatestChangeUtc!.Value, request.Note), cancellationToken);
    }
}

public sealed class AnswerRecordsCheckHandler(
    IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext, TimeProvider? clock = null)
    : IRequestHandler<AnswerRecordsCheckCommand>
{
    public async Task Handle(AnswerRecordsCheckCommand request, CancellationToken cancellationToken)
    {
        var incident = await RecordsCheckSteps.LoadAsync(db, tenantProvider, request.IncidentId, cancellationToken);
        var terms = await RecordsCheckDue.TermsAsync(db, incident.AgencyId, clock ?? TimeProvider.System, cancellationToken);
        if (!terms.On)
            throw new DomainException("records-review.off", "This agency doesn't have Records check approved reports.");
        var reading = await RecordsCheckDue.ReadAsync(db, incident, terms, cancellationToken);
        if (reading.State != RecordsCheckStates.WithOfficer)
            throw new DomainException("records-review.not-with-officer", "Records is not waiting for an answer on this report.");
        if (!(await RecordsCheckDue.OfficersAsync(db, incident, cancellationToken)).Contains(modificationContext.UserId))
            throw new DomainException("records-review.not-yours", "Only the report's officer, its creator or whoever submitted it answers Records.");
        if (reading.Last?.Id != request.LatestStepId)
            throw new DomainException(RecordsCheckSteps.ChangedCode, "Records sent this report back again since you opened it. Read the new note, then answer.");

        await RecordsCheckSteps.SaveAsync(db, IncidentRecordsCheck.Answered(
            incident, reading.Last, modificationContext.UserId, terms.UtcNow, reading.LatestChangeUtc!.Value, request.Answer, request.Note), cancellationToken);
    }
}

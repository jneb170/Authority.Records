using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.EntryTypes;

/// <summary>One answer a later entry would change, and the value it should now hold.</summary>
/// <param name="Answer">The NIBRS data element's number: one that follows the entries (7, 8, 9, 11, 13, 14, 24, 25, 33, 35 or 2A).</param>
/// <param name="EntryId">The offense or victim the answer is on; left out for the report's own answer (2A).</param>
/// <param name="Value">The value it should now hold, as the report stores it (several codes joined with commas); left out to empty it, which a victim's type (25) refuses: every victim has one.</param>
public sealed record FilledAnswerToFollow([property: AuditKeep] string Answer, Guid? EntryId, [property: AuditKeep] string? Value);

/// <summary>What became of one answer the request named.</summary>
/// <param name="Outcome">
/// Followed (it was untouched, and now holds the new value), Unchanged (it was untouched and already held it), NotListed (it is
/// not on the report's list of filled-in answers: the officer chose it, or changed it), Differs (it is listed, and the report
/// now holds another value than the one listed: it is left alone) or Kept (it is listed, and the new value would erase the drug
/// types not seized that the officer entered beside a property answer of None: it is left alone).
/// </param>
/// <param name="Value">The value the report holds after the request, for an answer that was followed or unchanged; never the officer's own.</param>
public sealed record FilledAnswerFollowedDto(string Answer, Guid? EntryId, string Outcome, string? Value);

/// <param name="Version">The report's version after the request, to send with the next save.</param>
/// <param name="VersionBefore">
/// The report's version this request changed it from. A form holding changes not saved, begun from that version, may go on from
/// <paramref name="Version"/>: only this request came between. One begun from another version may not, since somebody else's change did.
/// </param>
public sealed record FilledAnswersFollowedDto(Guid IncidentId, Guid Version, Guid VersionBefore, IReadOnlyList<FilledAnswerFollowedDto> Answers);

/// <summary>
/// Keeps untouched filled-in answers of a draft in step with a later entry (roadmap 4.13, entry by type, E13): for each answer
/// named, compare and set. An answer changes only while it is on the report's list of filled-in answers and still holds the
/// listed value; an answer the officer chose or changed is never changed here, and the answer says so for each. A change to the
/// report, so under its lock as any change to a draft is (refused while somebody else holds it) and the caller's scope, and
/// refused once the report is past Draft. A followed answer is one nobody has checked: the record of the check is emptied (E14).
/// It moves the report's version, so an editor of the entry opened before, which would save the old value as the officer's own, is
/// refused as stale when it sends the version it was read with; the answer holds the new version.
/// </summary>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record FollowFilledAnswersCommand(Guid IncidentId, IReadOnlyList<FilledAnswerToFollow> Answers)
    : IRequest<FilledAnswersFollowedDto>, ITargetsRecords
{
    /// <summary>The most answers one request names: more than a report's entries could have filled in.</summary>
    public const int MaxAnswers = 200;

    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class FollowFilledAnswersCommandValidator : AbstractValidator<FollowFilledAnswersCommand>
{
    public FollowFilledAnswersCommandValidator()
    {
        RuleFor(c => c.IncidentId).NotEmpty();
        RuleFor(c => c.Answers)
            .NotEmpty().WithMessage("Name the answers to keep in step.")
            .Must(l => l is null || l.Count <= FollowFilledAnswersCommand.MaxAnswers)
            .WithMessage($"Name at most {FollowFilledAnswersCommand.MaxAnswers} answers.")
            .Must(l => l is null || l.All(a => a is not null))
            .WithMessage("Each entry names an answer.")
            .Must(l => l is null || l.Where(a => a is not null).Select(a => (a.Answer, a.EntryId)).Distinct().Count() == l.Count(a => a is not null))
            .WithMessage("Each answer is named once.");
        RuleForEach(c => c.Answers).ChildRules(answer =>
        {
            answer.RuleFor(a => a.Answer).NotEmpty().MaximumLength(IncidentFilledAnswer.AnswerMaxLength);
            answer.RuleFor(a => a.EntryId).NotEqual(Guid.Empty);
            answer.RuleFor(a => a.Value).MaximumLength(IncidentFilledAnswer.ValueMaxLength);
        }).When(c => c.Answers is not null && c.Answers.All(a => a is not null));
    }
}

public sealed class FollowFilledAnswersHandler(IApplicationDbContext db, ITenantProvider tenant, IModificationContext context)
    : IRequestHandler<FollowFilledAnswersCommand, FilledAnswersFollowedDto>
{
    public async Task<FilledAnswersFollowedDto> Handle(FollowFilledAnswersCommand request, CancellationToken cancellationToken)
    {
        var incident = await IncidentNibrsSupport.LoadAsync(db, tenant, request.IncidentId, cancellationToken);
        var before = incident.ContentVersion;
        var answers = new List<FilledAnswerFollowedDto>(request.Answers.Count);
        foreach (var named in request.Answers)
        {
            // The report's own rules (Draft, the lock, an answer that follows, a value it takes) are the domain's, each time.
            var follow = incident.FollowFilledAnswer(named.Answer, named.EntryId ?? incident.Id, named.Value, context);
            // A victim's type decides which kind of name it may link, as its editor's save checks (1.13, D17). Nothing is saved yet.
            if (follow is { Answer: "25", Outcome: FilledAnswerFollowOutcome.Followed })
                await IncidentNibrsSupport.EnsureNameFitsTypeAsync(db, incident, incident.Victims.Single(v => v.Id == follow.EntryId), cancellationToken);
            answers.Add(new FilledAnswerFollowedDto(
                follow.Answer, named.EntryId, follow.Outcome.ToString(),
                follow.Outcome is FilledAnswerFollowOutcome.Followed or FilledAnswerFollowOutcome.Unchanged ? follow.Now : null));
        }

        await db.SaveChangesAsync(cancellationToken);
        return new FilledAnswersFollowedDto(incident.Id, incident.ContentVersion, before, answers);
    }
}

using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// Says whether the court's paper says what becomes of evidence: to return an item, destroy it or hand it over (1.11, D28; roadmap 1.20 PR 10e). Kept on the order
/// with who answered and when, and read when it is carried out (<see cref="CarryOutCourtOrderCommand"/>). It can be changed until then.
/// </summary>
/// <param name="ExpectedVersion">The order as the caller was shown it, as for its other details.</param>
/// <param name="DirectsEvidence">True where the order says so of any item; false where it says nothing of evidence.</param>
/// <remarks>
/// It is asked of every order that takes a record away, or a person out of one, as soon as it is received (<see cref="CourtOrder.AsksOfEvidence"/>): being asked tells
/// nobody that evidence is in custody. The trail has that somebody answered, and not what (D25).
/// </remarks>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record AnswerCourtOrderEvidenceCommand(
    Guid Id, Guid? ExpectedVersion, [property: AuditRedact(AuditMask.Omit)] bool DirectsEvidence) : IRequest;

/// <summary>What was answered of evidence on an order that is asked (<see cref="AnswerCourtOrderEvidenceCommand"/>).</summary>
/// <param name="DirectsEvidence">Null while nobody has answered.</param>
/// <param name="CanBeAnswered">False once the order is carried out or closed. It does not say whether the caller holds <c>court-order.carry-out</c>.</param>
public sealed record CourtOrderEvidenceAnswerDto(bool? DirectsEvidence, CourtOrderStepDto? Answered, bool CanBeAnswered);

public sealed class AnswerCourtOrderEvidenceValidator : AbstractValidator<AnswerCourtOrderEvidenceCommand>
{
    public AnswerCourtOrderEvidenceValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class AnswerCourtOrderEvidenceHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<AnswerCourtOrderEvidenceCommand>
{
    public async Task Handle(AnswerCourtOrderEvidenceCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.AnswerEvidence(request.DirectsEvidence, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}

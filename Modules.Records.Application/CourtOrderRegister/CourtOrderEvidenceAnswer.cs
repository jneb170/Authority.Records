using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// Says what the court's paper says of evidence, and whether that is done: to return an item, destroy it or hand it over (1.11, D28; roadmap 1.20 PR 10e). Kept on
/// the order with who answered and when, and read when it is carried out (<see cref="CarryOutCourtOrderCommand"/>). It can be changed until then.
/// </summary>
/// <param name="ExpectedVersion">The order as the caller was shown it, as for its other details.</param>
/// <param name="Answer">
/// One of <see cref="CourtOrders.EvidenceAnswers"/>: the paper says nothing of evidence; it says what becomes of some, and that is not done yet; it does, and that is done. Done is
/// their word, which the items still in custody do not refuse: the order's page shows them those (<see cref="CourtOrderEvidenceAnswerDto.StillHeld"/>), and whoever carries the order out again.
/// </param>
/// <remarks>
/// It is asked of every order that takes a record away, or a person out of one, as soon as it is received (<see cref="CourtOrder.AsksOfEvidence"/>): being asked tells
/// nobody that evidence is in custody. The trail has that somebody answered, and not what (D25).
/// </remarks>
[RequiresPermission(Permissions.CourtOrderCarryOut)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record AnswerCourtOrderEvidenceCommand(
    Guid Id, Guid? ExpectedVersion, [property: AuditRedact(AuditMask.Omit)] string Answer) : IRequest;

/// <summary>What was answered of evidence on an order that is asked (<see cref="AnswerCourtOrderEvidenceCommand"/>).</summary>
/// <param name="Answer">One of <see cref="CourtOrders.EvidenceAnswers"/>; null while nobody has answered.</param>
/// <param name="CanBeAnswered">False once the order is carried out or closed. It does not say whether the caller holds <c>court-order.carry-out</c>.</param>
/// <param name="StillHeld">
/// The evidence still in custody on the order's records, or on a report linked to one of them, as far as the caller may know of each item; null once the order cannot be answered any more.
/// It does not say that there is any other: where the caller may not look, carrying out an order whose answer is done is refused, whether or not there is.
/// </param>
public sealed record CourtOrderEvidenceAnswerDto(
    string? Answer, CourtOrderStepDto? Answered, bool CanBeAnswered, IReadOnlyList<CourtOrderEvidenceHeldDto>? StillHeld);

/// <summary>An item in custody that an order carried out now would leave there.</summary>
/// <param name="LineId">The line whose record lists it, or is linked to the report that does.</param>
public sealed record CourtOrderEvidenceHeldDto(Guid ItemId, string TagNumber, Guid LineId);

public sealed class AnswerCourtOrderEvidenceValidator : AbstractValidator<AnswerCourtOrderEvidenceCommand>
{
    public AnswerCourtOrderEvidenceValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Answer).Must(a => CourtOrders.EvidenceAnswers.Contains(a)).WithMessage($"Use one of: {string.Join(", ", CourtOrders.EvidenceAnswers)}.");
    }
}

public sealed class AnswerCourtOrderEvidenceHandler(IApplicationDbContext db, ITenantProvider tenant) : IRequestHandler<AnswerCourtOrderEvidenceCommand>
{
    public async Task Handle(AnswerCourtOrderEvidenceCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.AnswerEvidence(request.Answer, tenant.GetUserId(), DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken);
    }
}

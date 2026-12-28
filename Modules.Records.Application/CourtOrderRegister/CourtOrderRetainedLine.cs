using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// Says, on the line of a record that an order to destroy lets the agency keep closed (roadmap 1.20 PR 7b-3; specification 3.3, D16 and amendment B3), what
/// lifts the retention and the day the record is looked at again, or that the order's clause gives none. Typed by whoever writes the scope and confirmed
/// with it by a custodian of records; like a change to the line, it opens a scope that was declared or confirmed. A scope with such a line is not declared
/// complete, and not confirmed, until its line says both.
/// </summary>
/// <param name="LiftCondition">What lifts the retention, as the order or the law it cites has it.</param>
/// <param name="ReviewOn">The day from the clause. Not given with <paramref name="NoReviewDate"/>.</param>
/// <remarks>What lifts the retention can tell of the person, so it is left out of the audit trail like the record itself (D21, D25).</remarks>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record SetCourtOrderRetainedLineTermsCommand(
    Guid Id,
    Guid? ExpectedVersion,
    Guid LineId,
    [property: AuditRedact(AuditMask.Omit)] string? LiftCondition,
    DateOnly? ReviewOn,
    bool NoReviewDate = false) : IRequest;

public sealed class SetCourtOrderRetainedLineTermsValidator : AbstractValidator<SetCourtOrderRetainedLineTermsCommand>
{
    public SetCourtOrderRetainedLineTermsValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.LineId).NotEmpty();
        RuleFor(x => x.LiftCondition).NotEmpty().MaximumLength(CourtOrders.LiftConditionMaxLength);
        RuleFor(x => x.ReviewOn).Null().When(x => x.NoReviewDate).WithMessage("Give the day the retained record is looked at again, or say that the order gives none. Not both.");
        RuleFor(x => x.ReviewOn).NotNull().When(x => !x.NoReviewDate).WithMessage("Give the day the retained record is looked at again, or say that the order gives none.");
    }
}

public sealed class SetCourtOrderRetainedLineTermsHandler(IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser)
    : IRequestHandler<SetCourtOrderRetainedLineTermsCommand>
{
    public async Task Handle(SetCourtOrderRetainedLineTermsCommand request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var order = await CourtOrderRules.FindAsync(db, request.Id, cancellationToken);
        order.EnsureVersion(request.ExpectedVersion);
        order.EnsureBeforeCarryOut();
        var access = db.Access;
        // Like any change to a line: of a record the caller can open, or the line is not there for them.
        await CourtOrderRules.RequireLineRecordReadableAsync(db, currentUser, access, order, request.LineId, cancellationToken);
        if (order.ScopeLines.FirstOrDefault(l => l.Id == request.LineId) is { } line)
            await CourtOrderRules.RequireMayDecideOnAsync(db, currentUser, access, order, [(line.RecordType, line.RecordId)], cancellationToken);
        var shown = order.ScopeVersion;
        order.SetRetainedLineTerms(request.LineId, request.LiftCondition, request.ReviewOn, request.NoReviewDate);
        // What lifts the retention says nothing of any text: what was answered about the texts stands (B8).
        await CourtOrderTextReading.CarryAnswersAsync(db, order, shown, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }
}

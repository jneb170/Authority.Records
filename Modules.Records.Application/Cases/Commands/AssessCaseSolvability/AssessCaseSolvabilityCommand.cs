using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Cases.Commands.AssessCaseSolvability;

/// <summary>
/// Records which solvability factors the report shows; every factor not listed is "no". The
/// reporting officer confirms them, and the investigator or a supervisor can change them later.
/// Each answer is kept, so the case shows who said what. Needs no lock: it adds a row.
/// </summary>
/// <param name="PresentFactors">Codes from <see cref="SolvabilityFactors.All"/>; empty for "none of them".</param>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record AssessCaseSolvabilityCommand(Guid CaseId, IReadOnlyList<string> PresentFactors)
    : IRequest<Guid>, IRateLimitedCommand, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId)];
}

public sealed class AssessCaseSolvabilityValidator : AbstractValidator<AssessCaseSolvabilityCommand>
{
    public AssessCaseSolvabilityValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.PresentFactors).NotNull();
        RuleForEach(x => x.PresentFactors)
            .Must(code => SolvabilityFactors.IsKnown(code?.Trim()))
            .WithMessage("\"{PropertyValue}\" is not a solvability factor.");
    }
}

public sealed class AssessCaseSolvabilityHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser) : IRequestHandler<AssessCaseSolvabilityCommand, Guid>
{
    public async Task<Guid> Handle(AssessCaseSolvabilityCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        var userId = tenantProvider.GetUserId();

        await CaseCommandSupport.EnsureCanAssessSolvabilityAsync(db, caseRecord, userId, currentUser, cancellationToken);

        var assessment = caseRecord.AssessSolvability(request.PresentFactors, userId, DateTime.UtcNow);
        db.CaseSolvabilityAssessments.Add(assessment);
        await db.SaveChangesAsync(cancellationToken);
        return assessment.Id;
    }
}

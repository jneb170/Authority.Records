using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.CloseCase;

/// <summary>
/// Closes a case with a disposition. A supervisor action (the approval, until the request-and-
/// approve workflow exists). Records the disposition only: it does not set a NIBRS clearance.
/// </summary>
[RequiresRole(RoleNames.Supervisor, RoleNames.Admin)]
public sealed record CloseCaseCommand(Guid CaseId, string Disposition, string Reason) : IRequest;

public sealed class CloseCaseValidator : AbstractValidator<CloseCaseCommand>
{
    public CloseCaseValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.Disposition).Must(CaseDispositions.IsClosingDisposition)
            .WithMessage("Choose a closing disposition.");
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Describe the outcome before closing the case.")
            .MaximumLength(Case.MaxReasonLength);
    }
}

public sealed class CloseCaseHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    : IRequestHandler<CloseCaseCommand>
{
    public async Task Handle(CloseCaseCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);

        var hasArrest = await db.IncidentArrestLinks.AnyAsync(l => l.IncidentId == caseRecord.IncidentId, cancellationToken);

        var openTasks = await CaseCommandSupport.CountOpenTasksAsync(db, caseRecord.Id, cancellationToken);

        caseRecord.Close(request.Disposition, request.Reason, hasArrest, tenantProvider.GetUserId(), DateTime.UtcNow, openTasks);
        await db.SaveChangesAsync(cancellationToken);
    }
}

using FluentValidation;
using Modules.Records.Application.Common.Locks;

namespace Modules.Records.Application.Incidents.Commands.TakeOverIncidentLock;

public sealed class TakeOverIncidentLockCommandValidator : AbstractValidator<TakeOverIncidentLockCommand>
{
    public TakeOverIncidentLockCommandValidator()
    {
        RuleFor(x => x.IncidentId).NotEmpty();
        RuleFor(x => x.Reason).LockTakeoverReason();

        RuleFor(x => x.ExpectedHolderUserId)
            .NotEqual(Guid.Empty).WithMessage("The expected holder must be a user, or left out.");
    }
}

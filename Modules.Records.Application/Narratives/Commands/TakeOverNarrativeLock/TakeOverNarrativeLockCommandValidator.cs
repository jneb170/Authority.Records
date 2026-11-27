using FluentValidation;
using Modules.Records.Application.Common.Locks;

namespace Modules.Records.Application.Narratives.Commands.TakeOverNarrativeLock;

public sealed class TakeOverNarrativeLockCommandValidator : AbstractValidator<TakeOverNarrativeLockCommand>
{
    public TakeOverNarrativeLockCommandValidator()
    {
        RuleFor(x => x.NarrativeId).NotEmpty();
        RuleFor(x => x.Reason).LockTakeoverReason();

        RuleFor(x => x.ExpectedHolderUserId)
            .NotEqual(Guid.Empty).WithMessage("The expected holder must be a user, or left out.");
    }
}

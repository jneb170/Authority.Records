using FluentValidation;
using Modules.Records.Application.Common.Locks;

namespace Modules.Records.Application.Names.Commands.TakeOverNameLock;

public sealed class TakeOverNameLockCommandValidator : AbstractValidator<TakeOverNameLockCommand>
{
    public TakeOverNameLockCommandValidator()
    {
        RuleFor(x => x.NameId).NotEmpty();
        RuleFor(x => x.Reason).LockTakeoverReason();

        RuleFor(x => x.ExpectedHolderUserId)
            .NotEqual(Guid.Empty).WithMessage("The expected holder must be a user, or left out.");
    }
}

using FluentValidation;
using Modules.Records.Application.Common.Locks;

namespace Modules.Records.Application.Arrests.Commands.TakeOverArrestLock;

public sealed class TakeOverArrestLockCommandValidator : AbstractValidator<TakeOverArrestLockCommand>
{
    public TakeOverArrestLockCommandValidator()
    {
        RuleFor(x => x.ArrestId).NotEmpty();
        RuleFor(x => x.Reason).LockTakeoverReason();
    }
}

using FluentValidation;
using Modules.Records.Application.Common.Locks;

namespace Modules.Records.Application.Locations.Commands.TakeOverLocationLock;

public sealed class TakeOverLocationLockCommandValidator : AbstractValidator<TakeOverLocationLockCommand>
{
    public TakeOverLocationLockCommandValidator()
    {
        RuleFor(x => x.LocationId).NotEmpty();
        RuleFor(x => x.Reason).LockTakeoverReason();
    }
}

using FluentValidation;
using Modules.Records.Application.Common.Locks;

namespace Modules.Records.Application.Citations.Commands.TakeOverCitationLock;

public sealed class TakeOverCitationLockCommandValidator : AbstractValidator<TakeOverCitationLockCommand>
{
    public TakeOverCitationLockCommandValidator()
    {
        RuleFor(x => x.CitationId).NotEmpty();
        RuleFor(x => x.Reason).LockTakeoverReason();
    }
}

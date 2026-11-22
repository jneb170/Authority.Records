using FluentValidation;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Involvements.Commands.LinkLocationInvolvement;

public sealed class LinkLocationInvolvementCommandValidator : AbstractValidator<LinkLocationInvolvementCommand>
{
    public LinkLocationInvolvementCommandValidator()
    {
        RuleFor(x => x.OwnerType)
            .Must(InvolvementOwnerTypes.IsSupported)
            .WithMessage("Owner type must be Incident, Arrest or Citation.");
        RuleFor(x => x.OwnerId).NotEmpty();
        RuleFor(x => x.LocationId).NotEmpty();
        RuleFor(x => x.RoleId).NotEmpty().WithMessage("Role is required.");
    }
}

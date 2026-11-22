using FluentValidation;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;

public sealed class LinkNameInvolvementCommandValidator : AbstractValidator<LinkNameInvolvementCommand>
{
    public LinkNameInvolvementCommandValidator()
    {
        RuleFor(x => x.OwnerType)
            .Must(InvolvementOwnerTypes.IsSupported)
            .WithMessage("Owner type must be Incident, Arrest or Citation.");
        RuleFor(x => x.OwnerId).NotEmpty();
        RuleFor(x => x.NameId).NotEmpty();
        RuleFor(x => x.RoleId).NotEmpty().WithMessage("Role is required.");
    }
}

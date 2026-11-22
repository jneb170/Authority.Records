using FluentValidation;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Involvements.Commands.UpdateInvolvement;

public sealed class UpdateInvolvementCommandValidator : AbstractValidator<UpdateInvolvementCommand>
{
    public UpdateInvolvementCommandValidator()
    {
        RuleFor(x => x.IndexType).Must(MasterIndexTypes.IsSupported).WithMessage("Unsupported index type.");
        RuleFor(x => x.InvolvementId).NotEmpty();
        RuleFor(x => x.RoleId).NotEmpty().WithMessage("Role is required.");
    }
}

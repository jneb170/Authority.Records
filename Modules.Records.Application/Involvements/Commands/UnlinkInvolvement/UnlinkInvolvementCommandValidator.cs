using FluentValidation;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;

public sealed class UnlinkInvolvementCommandValidator : AbstractValidator<UnlinkInvolvementCommand>
{
    public UnlinkInvolvementCommandValidator()
    {
        RuleFor(x => x.IndexType).Must(MasterIndexTypes.IsSupported).WithMessage("Unsupported index type.");
        RuleFor(x => x.InvolvementId).NotEmpty();
    }
}

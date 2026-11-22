using FluentValidation;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameAddress;

public sealed class SaveNameAddressCommandValidator : NameProfileCommandValidator<SaveNameAddressCommand>
{
    public SaveNameAddressCommandValidator()
    {
        RuleFor(x => x.LocationId).NotEmpty().WithMessage("Location is required.");

        RuleFor(x => x.FromDate).Must(d => NotFuture(d)).WithMessage("The start date cannot be in the future.");
        RuleFor(x => x.ToDate).Must(d => NotFuture(d)).WithMessage("The end date cannot be in the future.");
        RuleFor(x => x.ToDate)
            .GreaterThanOrEqualTo(x => x.FromDate).WithMessage("The end date cannot be before the start date.")
            .When(x => x.FromDate.HasValue && x.ToDate.HasValue);
    }
}

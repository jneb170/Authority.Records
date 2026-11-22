using FluentValidation;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;

public sealed class SaveNameAdditionalDateOfBirthCommandValidator : NameProfileCommandValidator<SaveNameAdditionalDateOfBirthCommand>
{
    public SaveNameAdditionalDateOfBirthCommandValidator()
    {
        RuleFor(x => x.DateOfBirth)
            .NotEmpty().WithMessage("Date of birth is required.")
            .Must(d => NotFuture(d)).WithMessage("Date of birth cannot be in the future.")
            .GreaterThan(new DateTime(1900, 1, 1)).WithMessage("Date of birth must be after 1900.");
    }
}

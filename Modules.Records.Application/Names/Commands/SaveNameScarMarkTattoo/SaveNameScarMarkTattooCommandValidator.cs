using FluentValidation;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameScarMarkTattoo;

public sealed class SaveNameScarMarkTattooCommandValidator : NameProfileCommandValidator<SaveNameScarMarkTattooCommand>
{
    public SaveNameScarMarkTattooCommandValidator()
    {
        RuleFor(x => x.Description)
            .NotEmpty().WithMessage("Description is required.")
            .MaximumLength(500).WithMessage("Description must not exceed 500 characters.");
    }
}

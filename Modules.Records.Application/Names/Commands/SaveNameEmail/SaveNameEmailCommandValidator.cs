using FluentValidation;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameEmail;

public sealed class SaveNameEmailCommandValidator : NameProfileCommandValidator<SaveNameEmailCommand>
{
    public SaveNameEmailCommandValidator()
    {
        RuleFor(x => x.Address)
            .NotEmpty().WithMessage("Email address is required.")
            .MaximumLength(254).WithMessage("Email address must not exceed 254 characters.")
            .EmailAddress().WithMessage("Enter a valid email address.");
    }
}

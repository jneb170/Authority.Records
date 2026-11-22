using FluentValidation;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameAlias;

public sealed class SaveNameAliasCommandValidator : NameProfileCommandValidator<SaveNameAliasCommand>
{
    public SaveNameAliasCommandValidator()
    {
        RuleFor(x => x.LastOrBusinessName)
            .NotEmpty().WithMessage("Alias last name (or business name) is required.")
            .MaximumLength(250).WithMessage("Alias last/business name must not exceed 250 characters.");
        RuleFor(x => x.FirstName).MaximumLength(100).WithMessage("Alias first name must not exceed 100 characters.");
        RuleFor(x => x.MiddleName).MaximumLength(100).WithMessage("Alias middle name must not exceed 100 characters.");
    }
}

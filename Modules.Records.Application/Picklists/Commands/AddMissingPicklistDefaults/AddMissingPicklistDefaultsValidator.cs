using FluentValidation;

namespace Modules.Records.Application.Picklists.Commands.AddMissingPicklistDefaults;

public sealed class AddMissingPicklistDefaultsValidator : AbstractValidator<AddMissingPicklistDefaultsCommand>
{
    public AddMissingPicklistDefaultsValidator()
    {
        RuleFor(x => x.PicklistType)
            .Must(type => MissingPicklistDefaults.Lists.Contains(type))
            .WithMessage(x => $"Default items cannot be added to the {x.PicklistType} picklist this way.");
    }
}

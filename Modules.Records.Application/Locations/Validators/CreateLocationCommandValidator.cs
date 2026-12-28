using FluentValidation;
using Modules.Records.Application.Locations.Commands;
using Modules.Records.Application.Locations.Commands.CreateLocation;

namespace Modules.Records.Application.Locations.Validators;

public sealed class CreateLocationCommandValidator : AbstractValidator<CreateLocationCommand>
{
    public CreateLocationCommandValidator()
    {
        LocationFieldRules.AddLengths(this);
        LocationFieldRules.AddKindRules(this);
        LocationDuplicateCheck.AddRules(this);
    }
}

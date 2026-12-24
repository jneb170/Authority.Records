using FluentValidation;
using Modules.Records.Application.Common;
using Modules.Records.Application.Locations.Commands;
using Modules.Records.Application.Locations.Commands.SaveLocation;

namespace Modules.Records.Application.Locations.Validators;

/// <summary>The rules of <see cref="CreateLocationCommandValidator"/>, so a save cannot keep what a create refuses, and the kind, which a whole save must say.</summary>
public sealed class SaveLocationCommandValidator : AbstractValidator<SaveLocationCommand>
{
    public SaveLocationCommandValidator()
    {
        RuleFor(x => x.ExpectedVersion).RequiredRecordVersion();
        RuleFor(x => x.Kind).NotNull().WithMessage("Say what kind of location it is.");
        LocationFieldRules.AddLengths(this, isSave: true);
        LocationFieldRules.AddKindRules(this, isSave: true);
        LocationDuplicateCheck.AddRules(this);
    }
}

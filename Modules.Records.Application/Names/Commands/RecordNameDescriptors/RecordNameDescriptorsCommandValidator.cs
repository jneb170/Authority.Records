using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.RecordNameDescriptors;

public sealed class RecordNameDescriptorsCommandValidator : NameProfileCommandValidator<RecordNameDescriptorsCommand>
{
    public RecordNameDescriptorsCommandValidator(IAgencyWallClock agencyClock)
    {
        RuleFor(x => x.EffectiveDate)
            .NotEmpty().WithMessage("The date of the description is required.")
            .Must(d => NotFuture(d, agencyClock)).WithMessage("A description cannot take effect in the future.");

        RuleFor(x => x.HeightInches)
            .InclusiveBetween(1, 120).WithMessage("Height must be between 1 and 120 inches.")
            .When(x => x.HeightInches.HasValue);

        RuleFor(x => x.WeightLbs)
            .InclusiveBetween(1, 1000).WithMessage("Weight must be between 1 and 1000 lbs.")
            .When(x => x.WeightLbs.HasValue);

        RuleFor(x => x)
            .Must(x => x.HeightInches.HasValue || x.WeightLbs.HasValue || x.HairColorId.HasValue
                       || x.EyeColorId.HasValue || x.SkinToneId.HasValue)
            .WithName("Description")
            .WithMessage("Enter at least one descriptor to record.");
    }
}

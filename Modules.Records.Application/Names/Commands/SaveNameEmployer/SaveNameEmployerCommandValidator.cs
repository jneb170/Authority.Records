using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.Commands.SaveNameEmployer;

public sealed class SaveNameEmployerCommandValidator : NameProfileCommandValidator<SaveNameEmployerCommand>
{
    public SaveNameEmployerCommandValidator(IAgencyWallClock agencyClock)
    {
        RuleFor(x => x.EmployerName)
            .NotEmpty().WithMessage("Employer name is required.")
            .MaximumLength(250).WithMessage("Employer name must not exceed 250 characters.");
        RuleFor(x => x.Occupation).MaximumLength(100).WithMessage("Occupation must not exceed 100 characters.");
        RuleFor(x => x.EmployerNameId)
            .NotEqual(x => x.NameId).WithMessage("A name cannot be its own employer.")
            .When(x => x.EmployerNameId.HasValue);

        RuleFor(x => x.FromDate).Must(d => NotFuture(d, agencyClock)).WithMessage("The start date cannot be in the future.")
            .When(x => x.ItemId is null);
        RuleFor(x => x.ToDate).Must(d => NotFuture(d, agencyClock)).WithMessage("The end date cannot be in the future.")
            .When(x => x.ItemId is null);
        RuleFor(x => x.ToDate)
            .GreaterThanOrEqualTo(x => x.FromDate).WithMessage("The end date cannot be before the start date.")
            .When(x => x.FromDate.HasValue && x.ToDate.HasValue);
    }
}

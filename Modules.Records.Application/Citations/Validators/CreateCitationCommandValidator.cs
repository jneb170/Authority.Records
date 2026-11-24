using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations.Commands.CreateCitation;

namespace Modules.Records.Application.Citations.Validators;

public sealed class CreateCitationCommandValidator : AbstractValidator<CreateCitationCommand>
{
    public CreateCitationCommandValidator(IAgencyWallClock agencyClock)
    {
        RuleFor(x => x.Description)
            .MaximumLength(500).WithMessage("Description must not exceed 500 characters.");

        RuleFor(x => x.IssueDate)
            .NotEmpty().WithMessage("Issue date is required.")
            .LessThanOrEqualTo(_ => agencyClock.Now).WithMessage("Issue date cannot be in the future.");
    }
}

using FluentValidation;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Involvements.Commands.UpdateReportPerson;

public sealed class UpdateReportPersonCommandValidator : AbstractValidator<UpdateReportPersonCommand>
{
    public UpdateReportPersonCommandValidator()
    {
        RuleFor(x => x.InvolvementId).NotEmpty();
        RuleFor(x => x.RoleId).NotEmpty().WithMessage("Role is required.");
        RuleFor(x => x.EstimatedAgeLow)
            .InclusiveBetween(0, PersonAge.Maximum)
            .When(x => x.EstimatedAgeLow.HasValue)
            .WithMessage($"An estimated age must be between 0 and {PersonAge.Maximum}.");
        RuleFor(x => x.EstimatedAgeHigh)
            .InclusiveBetween(0, PersonAge.Maximum)
            .When(x => x.EstimatedAgeHigh.HasValue)
            .WithMessage($"An estimated age must be between 0 and {PersonAge.Maximum}.");
        RuleFor(x => x)
            .Must(x => x.EstimatedAgeLow <= x.EstimatedAgeHigh)
            .When(x => x.EstimatedAgeLow.HasValue && x.EstimatedAgeHigh.HasValue)
            .WithName(nameof(UpdateReportPersonCommand.EstimatedAgeLow))
            .WithMessage("The lower estimated age cannot be above the higher one.");
        // Measured as stored: the description is trimmed before it is saved.
        RuleFor(x => x.DescriptionAtTime)
            .Must(d => d is null || d.Trim().Length <= NameInvolvement.DescriptionMaxLength)
            .WithMessage($"The description at the time cannot be longer than {NameInvolvement.DescriptionMaxLength} characters.");
    }
}

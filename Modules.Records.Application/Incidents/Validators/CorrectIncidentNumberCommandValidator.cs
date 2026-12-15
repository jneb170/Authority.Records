using FluentValidation;
using Modules.Records.Application.Incidents.Commands.CorrectIncidentNumber;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.Validators;

/// <summary>
/// The corrected number and the reason, checked before the handler runs so a client gets them as field errors: the
/// number by the rules the domain applies (<see cref="IncidentNumberCorrectionRules"/>), the reason as a void's is.
/// </summary>
public sealed class CorrectIncidentNumberCommandValidator : AbstractValidator<CorrectIncidentNumberCommand>
{
    public CorrectIncidentNumberCommandValidator()
    {
        RuleFor(x => x.IncidentId)
            .NotEmpty();

        RuleFor(x => x.IncidentNumber)
            .Custom((number, context) =>
            {
                if (IncidentNumberCorrectionRules.Problem(IncidentNumberCorrectionRules.Normalize(number)) is { } problem)
                    context.AddFailure(problem.Message);
            });

        RuleFor(x => x.Reason)
            .Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("Say why the incident number is being corrected.")
            .Must(r => r is null || r.Trim().Length <= IncidentNumberCorrectionRules.ReasonMaxLength)
                .WithMessage($"The reason can't be longer than {IncidentNumberCorrectionRules.ReasonMaxLength} characters.");
    }
}

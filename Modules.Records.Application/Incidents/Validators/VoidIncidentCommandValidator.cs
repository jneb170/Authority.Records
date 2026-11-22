using FluentValidation;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Validators;

public sealed class VoidIncidentCommandValidator : AbstractValidator<VoidIncidentCommand>
{
    public VoidIncidentCommandValidator()
    {
        RuleFor(x => x.IncidentId)
            .NotEmpty();

        RuleFor(x => x.Reason)
            .Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("A reason is required to void an incident.")
            .Must(r => r is null || r.Trim().Length <= Incident.VoidReasonMaxLength)
                .WithMessage($"The void reason can't be longer than {Incident.VoidReasonMaxLength} characters.");
    }
}

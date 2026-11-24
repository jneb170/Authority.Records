using FluentValidation;
using Modules.Records.Application.Incidents.Commands.ReopenIncident;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Validators;

public sealed class ReopenIncidentCommandValidator : AbstractValidator<ReopenIncidentCommand>
{
    public ReopenIncidentCommandValidator()
    {
        RuleFor(x => x.IncidentId)
            .NotEmpty();

        RuleFor(x => x.Reason)
            .Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("A reason is required to reopen an incident.")
            .Must(r => r is null || r.Trim().Length <= Incident.ReopenReasonMaxLength)
                .WithMessage($"The reopen reason can't be longer than {Incident.ReopenReasonMaxLength} characters.");
    }
}

using FluentValidation;
using Modules.Records.Application.Incidents.Commands.CreateIncident;

namespace Modules.Records.Application.Incidents.Validators;

public sealed class CreateIncidentCommandValidator : AbstractValidator<CreateIncidentCommand>
{
    public CreateIncidentCommandValidator()
    {
        // The create page limits the description to 500 characters; a later save allows the record's full length.
        RuleFor(x => x.Details).SetValidator(new IncidentDetailsValidator(maxDescriptionLength: 500));
    }
}

using FluentValidation;
using Modules.Records.Application.Common;
using Modules.Records.Application.Incidents.Validators;

namespace Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;

public sealed class UpdateIncidentDetailsCommandValidator : AbstractValidator<UpdateIncidentDetailsCommand>
{
    public UpdateIncidentDetailsCommandValidator()
    {
        RuleFor(x => x.Details).SetValidator(new IncidentDetailsValidator());

        RuleFor(x => x.OccurredOnTimeZoneId)
            .Must(EntryTimeZone.IsValid)
            .WithMessage(EntryTimeZone.InvalidMessage);
    }
}

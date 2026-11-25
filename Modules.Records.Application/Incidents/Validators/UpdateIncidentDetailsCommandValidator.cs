using FluentValidation;
using Modules.Records.Application.Common;
using Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;

namespace Modules.Records.Application.Incidents.Validators;

public sealed class UpdateIncidentDetailsCommandValidator : AbstractValidator<UpdateIncidentDetailsCommand>
{
    public UpdateIncidentDetailsCommandValidator()
    {
        RuleFor(x => x.OccurredOnTimeZoneId)
            .Must(EntryTimeZone.IsValid)
            .WithMessage(EntryTimeZone.InvalidMessage);
    }
}

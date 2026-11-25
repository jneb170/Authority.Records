using FluentValidation;
using Modules.Records.Application.Common;

namespace Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;

public sealed class UpdateIncidentDetailsCommandValidator : AbstractValidator<UpdateIncidentDetailsCommand>
{
    public UpdateIncidentDetailsCommandValidator()
    {
        RuleFor(x => x.OccurredOnTimeZoneId)
            .Must(EntryTimeZone.IsValid)
            .WithMessage(EntryTimeZone.InvalidMessage);
    }
}

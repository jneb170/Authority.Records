using FluentValidation;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Incidents.Commands.CreateIncident;

namespace Modules.Records.Application.Incidents.Validators;

public sealed class CreateIncidentCommandValidator : AbstractValidator<CreateIncidentCommand>
{
    public CreateIncidentCommandValidator(TimeProvider? time = null)
    {
        var clock = time ?? TimeProvider.System;

        // The create page limits the description to 500 characters; a later save allows the record's full length.
        RuleFor(x => x.Details).SetValidator(new IncidentDetailsValidator(maxDescriptionLength: 500));

        // Post-MVP item 2: a report is not taken in the future.
        When(x => x.ReportedOn is not null, () =>
            RuleFor(x => x.ReportedOn!.Value)
                .Must(reported => !IncidentTimeRules.InFuture(reported, clock))
                .WithMessage(IncidentTimeRules.ReportedInFutureMessage)
                .OverridePropertyName(nameof(CreateIncidentCommand.ReportedOn)));

        RuleFor(x => x.EntryTypeId).NotEqual(Guid.Empty).When(x => x.EntryTypeId is not null);
    }
}

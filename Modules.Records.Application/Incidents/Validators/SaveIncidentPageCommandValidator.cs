using FluentValidation;
using Modules.Records.Application.Common;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;

namespace Modules.Records.Application.Incidents.Validators;

public sealed class SaveIncidentPageCommandValidator : AbstractValidator<SaveIncidentPageCommand>
{
    public SaveIncidentPageCommandValidator(TimeProvider? time = null)
    {
        var clock = time ?? TimeProvider.System;
        RuleFor(x => x.IncidentId)
            .NotEmpty().WithMessage("Incident is required.");
        RuleFor(x => x.ExpectedVersion).RequiredRecordVersion();

        RuleFor(x => x.Details)
            .NotNull().WithMessage("Incident details are required.")
            .SetValidator(new IncidentDetailsValidator());

        RuleFor(x => x.ChargeIdsToAdd)
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Charge add operations must reference valid charges.");

        RuleFor(x => x.ChargeIdsToRemove)
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Charge remove operations must reference valid charges.");

        RuleFor(x => x.OccurredOnTimeZoneId)
            .Must(EntryTimeZone.IsValid)
            .WithMessage(EntryTimeZone.InvalidMessage);

        // Post-MVP item 2: the order the incident keeps (Incident.EnsureTimesInOrder, which refuses the same on any other
        // path), here so the screen can show each on its field. Instants, compared to the minute as the domain compares them.
        When(x => x.When?.OccurredTo is not null, () =>
            RuleFor(x => x.When!.OccurredTo!.Value)
                .Must((cmd, _) => cmd.OccurredOn is not null)
                .WithMessage("Enter when it occurred from before when it occurred to.")
                .Must((cmd, to) => cmd.OccurredOn is not { } from || IncidentTimeRules.NotBefore(to, from))
                .WithMessage("Occurred to can't be before occurred from.")
                .Must(to => !IncidentTimeRules.InFuture(to, clock))
                .WithMessage("Occurred to can't be in the future.")
                .OverridePropertyName("When.OccurredTo"));

        When(x => x.When?.ReportedOn is not null, () =>
            RuleFor(x => x.When!.ReportedOn!.Value)
                .Must((cmd, reported) => cmd.OccurredOn is not { } from || IncidentTimeRules.NotBefore(reported, from))
                .WithMessage("Reported on can't be before occurred from.")
                .Must(reported => !IncidentTimeRules.InFuture(reported, clock))
                .WithMessage(IncidentTimeRules.ReportedInFutureMessage)
                .OverridePropertyName("When.ReportedOn"));
    }
}

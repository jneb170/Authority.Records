using Modules.Records.Application.Common;
using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;

namespace Modules.Records.Application.Arrests.Validators;

public sealed class CreateArrestCommandValidator : AbstractValidator<CreateArrestCommand>
{
    public CreateArrestCommandValidator(IAgencyWallClock agencyClock)
    {
        RuleFor(x => x.NameId)
            .NotEmpty().WithMessage("Linked name is required.");

        RuleFor(x => x.ArrestedAt)
            .NotEmpty().WithMessage("Arrest date is required.")
            // Read in the zone the screen showed, under the agency's policy, and compared as an instant (#134).
            // With "time unknown" only the date is stored (midnight), so only the date is checked.
            .Custom((at, context) => EntryTimeValidation.AddFailures(
                context, agencyClock,
                context.InstanceToValidate.ArrestedAtTimeUnknown ? at.Date : at,
                context.InstanceToValidate.EntryTimeZoneId,
                context.InstanceToValidate.ArrestedAtTimeUnknown ? null : context.InstanceToValidate.ArrestedAtChoice,
                "Arrest time cannot be in the future."));

        RuleFor(x => x.ArrestNum)
            .MaximumLength(SaveArrestPageCommandValidator.ArrestNumMaxLength).WithMessage($"Arrest number must not exceed {SaveArrestPageCommandValidator.ArrestNumMaxLength} characters.");

        RuleFor(x => x.EntryTimeZoneId)
            .Must(EntryTimeZone.IsValid)
            .WithMessage(EntryTimeZone.InvalidMessage);

        // As the save's charges to add (1.25 PR 8): an empty id is refused, not dropped.
        RuleFor(x => x.ChargeIds)
            .Must(ids => ids is null || ids.All(id => id != Guid.Empty))
            .WithMessage("Charge add operations must reference valid charges.");

        RuleFor(x => x.ArrestTypeId)
            .NotEqual(Guid.Empty).WithMessage("Choose an arrest type, or leave it out.");
    }
}

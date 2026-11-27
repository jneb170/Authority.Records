using FluentValidation;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.PropertyItems.Commands.CreatePropertyItem;

public sealed class CreatePropertyItemCommandValidator : AbstractValidator<CreatePropertyItemCommand>
{
    public const int ReasonMaxLength = 500;

    public CreatePropertyItemCommandValidator()
    {
        RuleFor(x => x.Details).NotNull().SetValidator(new PropertyItemDetailsValidator());
        RuleFor(x => x.NotDuplicateReason).MaximumLength(ReasonMaxLength);
        RuleFor(x => x.ReviewedMatchItemIds!.Count)
            .LessThanOrEqualTo(PropertyMatchFinder.MaxCandidatesReturned)
            .When(x => x.ReviewedMatchItemIds is not null)
            .WithName(nameof(CreatePropertyItemCommand.ReviewedMatchItemIds));

        // Roadmap 1.9 D24: a new vehicle-coded item that names no vehicle record takes no VIN, and on a vehicle any
        // serial is one. The item's save keeps the serial of an item entered before D24 (the aggregate's rule).
        RuleFor(x => x.Details.SerialNumberState)
            .Must(s => s?.Trim() != PropertySerialStates.Known)
            .When(x => x.Details is { VehicleId: null } d
                       && NibrsCodes.MotorVehicleDescriptions.Contains(d.PropertyDescriptionCode?.Trim() ?? string.Empty))
            .WithMessage("A vehicle's VIN is recorded on its vehicle record. Add the vehicle to the vehicle index and name it here, "
                         + "and give this item's serial number as none or unknown.");
    }
}

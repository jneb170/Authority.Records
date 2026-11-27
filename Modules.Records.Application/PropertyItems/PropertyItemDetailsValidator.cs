using FluentValidation;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.PropertyItems;

/// <summary>
/// The field rules of a property item, for the create and save requests. The aggregate checks the
/// same and more (firearm fields, identifiable); these give each field its own message, keyed by
/// field, before anything is loaded.
/// </summary>
public sealed class PropertyItemDetailsValidator : AbstractValidator<PropertyItemDetailsInput>
{
    public PropertyItemDetailsValidator()
    {
        RuleFor(x => x.PropertyDescriptionCode)
            .NotEmpty().WithMessage("Choose a property description.")
            .Must(c => NibrsCodes.PropertyDescription.Contains(c?.Trim()))
            .When(x => !string.IsNullOrWhiteSpace(x.PropertyDescriptionCode), ApplyConditionTo.CurrentValidator)
            .WithMessage("The property description must be a NIBRS property description code.");

        RuleFor(x => x.SerialNumberState)
            .Must(PropertySerialStates.IsSupported)
            .WithMessage($"The serial number state must be one of: {string.Join(", ", PropertySerialStates.All)}.");

        RuleFor(x => x.SerialNumber)
            .Must(s => PropertyNumbers.Normalize(s) is not null)
            .When(x => x.SerialNumberState == PropertySerialStates.Known)
            .WithMessage("Enter the serial number, or say that the item has none or that it is unknown.");
        RuleFor(x => x.SerialNumber)
            .Empty()
            .When(x => x.SerialNumberState != PropertySerialStates.Known)
            .WithMessage("A serial number is recorded only when its state is Known.");
        RuleFor(x => x.SerialNumber)
            .MaximumLength(PropertyItem.SerialNumberAsMarkedMaxLength)
            .Must(s => PropertyNumbers.Normalize(s) is not { Length: > PropertyItem.SerialNumberMaxLength })
            .WithMessage($"A serial number cannot have more than {PropertyItem.SerialNumberMaxLength} letters and digits.");
        RuleFor(x => x.OwnerAppliedNumber)
            .MaximumLength(PropertyItem.SerialNumberAsMarkedMaxLength)
            .Must(s => string.IsNullOrWhiteSpace(s) || PropertyNumbers.Normalize(s) is not null)
            .WithMessage("An owner-applied number must have at least one letter or digit.")
            .Must(s => PropertyNumbers.Normalize(s) is not { Length: > PropertyItem.SerialNumberMaxLength })
            .WithMessage($"An owner-applied number cannot have more than {PropertyItem.SerialNumberMaxLength} letters and digits.");

        RuleFor(x => x.IsIdentifiable)
            .NotNull()
            .WithMessage("Say whether the item can be told apart from others like it.");

        RuleFor(x => x.IsIdentifiable)
            .Equal(true)
            .When(x => (x.SerialNumberState == PropertySerialStates.Known && !string.IsNullOrWhiteSpace(x.SerialNumber))
                       || !string.IsNullOrWhiteSpace(x.OwnerAppliedNumber))
            .WithMessage("An item with a serial number or an owner-applied number can be told apart, so it is identifiable.");

        RuleFor(x => x.ArticleTypeCode).MaximumLength(PropertyItem.CodeMaxLength);
        RuleFor(x => x.GunTypeCode).MaximumLength(PropertyItem.CodeMaxLength);
        RuleFor(x => x.GunMakeCode).MaximumLength(PropertyItem.CodeMaxLength);
        RuleFor(x => x.Make).MaximumLength(PropertyItem.MakeMaxLength);
        RuleFor(x => x.Model).MaximumLength(PropertyItem.ModelMaxLength);
        RuleFor(x => x.Color).MaximumLength(PropertyItem.ColorMaxLength);
        RuleFor(x => x.Size).MaximumLength(PropertyItem.SizeMaxLength);
        RuleFor(x => x.Description).MaximumLength(PropertyItem.DescriptionMaxLength);
        RuleFor(x => x.Finish).MaximumLength(PropertyItem.FinishMaxLength);
        RuleFor(x => x.Importer).MaximumLength(PropertyItem.ImporterMaxLength);

        RuleFor(x => x.Caliber)
            .MaximumLength(PropertyItem.CaliberMaxLength)
            .Must(c => c!.Trim().All(char.IsAsciiDigit))
            .When(x => !string.IsNullOrWhiteSpace(x.Caliber))
            .WithMessage("The caliber is written in digits only, as NCIC does (9 for 9 mm, 12 for 12 gauge).");
        // Checked as stored (rounded to tenths), so 0.04 is not accepted and then saved as 0.0.
        RuleFor(x => x.BarrelLength)
            .Must(b => decimal.Round(b!.Value, 1) is > 0 and <= PropertyItem.BarrelLengthMax)
            .When(x => x.BarrelLength is not null)
            .WithMessage($"The barrel length must be over 0 and no more than {PropertyItem.BarrelLengthMax} inches.");

        // One fact, one place (roadmap 1.9 D24): an item that names a vehicle record is that vehicle, whose record holds
        // its VIN, owner-applied number, make and model. Each refusal is on the field the user would have to clear.
        When(x => x.VehicleId is not null, () =>
        {
            RuleFor(x => x.VehicleId).NotEqual(Guid.Empty).WithMessage("Choose the vehicle record.");
            RuleFor(x => x.PropertyDescriptionCode)
                .Must(c => NibrsCodes.MotorVehicleDescriptions.Contains(c?.Trim() ?? string.Empty))
                .When(x => !string.IsNullOrWhiteSpace(x.PropertyDescriptionCode))
                .WithMessage("Only an item described as a vehicle (03, 05, 24, 28 or 37) can name a vehicle record.");
            RuleFor(x => x.SerialNumberState)
                .Must(s => s?.Trim() != PropertySerialStates.Known)
                .WithMessage("An item that names a vehicle record takes its VIN from the vehicle: give its serial number as none or unknown.");
            RuleFor(x => x.OwnerAppliedNumber)
                .Empty()
                .WithMessage("An item that names a vehicle record takes its owner-applied number from the vehicle.");
            RuleFor(x => x.Make)
                .Empty()
                .WithMessage("An item that names a vehicle record takes its make from the vehicle.");
            RuleFor(x => x.Model)
                .Empty()
                .WithMessage("An item that names a vehicle record takes its model from the vehicle.");
        });

        RuleFor(x => x)
            .Must(x => x.PropertyDescriptionCode?.Trim() == NibrsCodes.PropertyFirearms)
            .When(HasFirearmFields)
            .WithName("GunTypeCode")
            .WithMessage("Firearm details are recorded only on an item described as firearms (13).");
    }

    private static bool HasFirearmFields(PropertyItemDetailsInput x) =>
        !string.IsNullOrWhiteSpace(x.GunTypeCode) || !string.IsNullOrWhiteSpace(x.GunMakeCode)
        || !string.IsNullOrWhiteSpace(x.Caliber) || x.BarrelLength is not null
        || !string.IsNullOrWhiteSpace(x.Finish) || !string.IsNullOrWhiteSpace(x.Importer);
}

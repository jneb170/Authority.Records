using Modules.Records.Application.Common;
using FluentValidation;
using Modules.Records.Application.Locations.Commands.UpdateLocationDetails;

namespace Modules.Records.Application.Locations.Validators;

/// <summary>
/// The same field rules as <see cref="CreateLocationCommandValidator"/>, so an edit cannot save what a create refuses
/// (a blank street or city, or a value longer than its column). The HTTP API sends this command as the page does.
/// </summary>
public sealed class UpdateLocationDetailsCommandValidator : AbstractValidator<UpdateLocationDetailsCommand>
{
    public UpdateLocationDetailsCommandValidator()
    {
        RuleFor(x => x.ExpectedVersion).RequiredRecordVersion();
        RuleFor(x => x.StreetAddress)
            .NotEmpty().WithMessage("Street address is required.")
            .MaximumLength(200).WithMessage("Street address must not exceed 200 characters.");

        RuleFor(x => x.City)
            .NotEmpty().WithMessage("City is required.")
            .MaximumLength(100).WithMessage("City must not exceed 100 characters.");

        RuleFor(x => x.StreetNumber)
            .MaximumLength(20).WithMessage("Street number must not exceed 20 characters.")
            .When(x => x.StreetNumber != null);

        RuleFor(x => x.Zip)
            .MaximumLength(10).WithMessage("Zip code must not exceed 10 characters.")
            .When(x => x.Zip != null);

        RuleFor(x => x.AptSuite)
            .MaximumLength(50).WithMessage("Apt/Suite must not exceed 50 characters.")
            .When(x => x.AptSuite != null);

        RuleFor(x => x.Coordinates)
            .MaximumLength(100).WithMessage("Coordinates must not exceed 100 characters.")
            .When(x => x.Coordinates != null);

        RuleFor(x => x.CommonPlaceName)
            .MaximumLength(250).WithMessage("Common place name must not exceed 250 characters.")
            .When(x => x.CommonPlaceName != null);

        RuleFor(x => x.Comments)
            .MaximumLength(500).WithMessage("Comments must not exceed 500 characters.")
            .When(x => x.Comments != null);

        RuleFor(x => x.Address)
            .MaximumLength(500).WithMessage("Address must not exceed 500 characters.")
            .When(x => x.Address != null);
    }
}

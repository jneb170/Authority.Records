using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Profile;

namespace Modules.Records.Application.Names.DriversLicenseScan;

/// <summary>The location index's own limits (see <c>CreateLocationCommandValidator</c>), and no future start date.</summary>
public sealed class AddLicenseAddressToNameCommandValidator : NameProfileCommandValidator<AddLicenseAddressToNameCommand>
{
    public AddLicenseAddressToNameCommandValidator(IAgencyWallClock agencyClock)
    {
        RuleFor(x => x.Street1)
            .NotEmpty().WithMessage("The street address is required.")
            .MaximumLength(200).WithMessage("The street address must not exceed 200 characters.");

        RuleFor(x => x.Street2)
            .MaximumLength(50).WithMessage("The apartment or suite must not exceed 50 characters.");

        RuleFor(x => x.City)
            .NotEmpty().WithMessage("The city is required.")
            .MaximumLength(100).WithMessage("The city must not exceed 100 characters.");

        RuleFor(x => x.PostalCode)
            .MaximumLength(10).WithMessage("The ZIP code must not exceed 10 characters.");

        RuleFor(x => x.AsOf)
            .Must(d => NotFuture(d, agencyClock)).WithMessage("The card's issue date cannot be in the future.");
    }
}

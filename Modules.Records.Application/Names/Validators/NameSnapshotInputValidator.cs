using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;

namespace Modules.Records.Application.Names.Validators;

/// <summary>
/// A person or business as they were on a record (an arrest's arrestee, a citation's defendant): what a name holds,
/// under the name's rules, each text no wider than the snapshot's column (1.25 slice B for arrests, PR 6 for
/// citations). The pages' inputs bounded these; a client is not behind them. The two snapshot tables have the same
/// widths (<c>ArrestNameSnapshotConfiguration</c>, <c>CitationNameSnapshotConfiguration</c>).
/// </summary>
public sealed class NameSnapshotInputValidator : AbstractValidator<NameSnapshotInput>
{
    public NameSnapshotInputValidator(IAgencyWallClock agencyClock)
    {
        RuleFor(x => x.NameType)
            .NotEmpty().WithMessage("At Time Of name type is required.");

        RuleFor(x => x.LastOrBusinessName)
            .NotEmpty().WithMessage("At Time Of last or business name is required.");

        this.AddNameTypeRule(x => x.NameType);
        this.AddIdentityLengthRules(x => x.PlaceOfBirth, x => x.FbiNumber, x => x.LocalNumber);
        this.AddBirthNotInFutureRule(x => x.DateOfBirth, agencyClock);
        this.AddDeceasedAfterBirthRule(x => x.DateOfBirth, x => x.DeceasedDate);
        RuleFor(x => x.LastOrBusinessName).MaximumLength(250).WithMessage("Last/Business name must not exceed 250 characters.");
        RuleFor(x => x.FirstName).MaximumLength(100).WithMessage("First name must not exceed 100 characters.");
        RuleFor(x => x.MiddleName).MaximumLength(100).WithMessage("Middle name must not exceed 100 characters.");
        RuleFor(x => x.DriversLicenseNumber).MaximumLength(50).WithMessage("Driver's license number must not exceed 50 characters.");
        RuleFor(x => x.PrimaryPhone).MaximumLength(25).WithMessage("Primary phone must not exceed 25 characters.");
        RuleFor(x => x.PrimaryPhoneExtension).MaximumLength(10).WithMessage("Primary phone extension must not exceed 10 characters.");
        RuleFor(x => x.WorkPhone).MaximumLength(25).WithMessage("Work phone must not exceed 25 characters.");
        RuleFor(x => x.WorkPhoneExtension).MaximumLength(10).WithMessage("Work phone extension must not exceed 10 characters.");
        RuleFor(x => x.OtherPhone).MaximumLength(25).WithMessage("Other phone must not exceed 25 characters.");
        RuleFor(x => x.OtherPhoneExtension).MaximumLength(10).WithMessage("Other phone extension must not exceed 10 characters.");
        RuleFor(x => x.SocialSecurityNumber).ValidSocialSecurityNumber();
        RuleFor(x => x.HeightInches).InclusiveBetween(1, 120).WithMessage("Height must be between 1 and 120 inches.");
        RuleFor(x => x.WeightLbs).InclusiveBetween(1, 1000).WithMessage("Weight must be between 1 and 1000 lbs.");
        // The marks that stand for a protected person's name count for nothing: the save keeps the text recorded, or refuses one too long (CopiedAddressWords).
        RuleFor(x => x.PrimaryAddress!.Address).Must(FitsAsSent).WithMessage("The primary address must not exceed 500 characters.")
            .When(x => x.PrimaryAddress is not null);
        RuleFor(x => x.SecondaryAddress!.Address).Must(FitsAsSent).WithMessage("The secondary address must not exceed 500 characters.")
            .When(x => x.SecondaryAddress is not null);

        static bool FitsAsSent(string? address) => LocationFieldRules.LengthSent(address) <= LocationFieldRules.TextMaxLength;
    }
}

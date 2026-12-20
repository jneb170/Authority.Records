using Modules.Records.Application.Common;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.Commands.CreateName;
using FluentValidation;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;

namespace Modules.Records.Application.Names.Validators;

public sealed class UpdateNameDetailsCommandValidator : AbstractValidator<UpdateNameDetailsCommand>
{
    public UpdateNameDetailsCommandValidator(IAgencyWallClock agencyClock)
    {
        RuleFor(x => x.ExpectedVersion).RequiredRecordVersion();
        this.AddNameTypeRule(x => x.NameType);
        this.AddIdentityLengthRules(x => x.PlaceOfBirth, x => x.FbiNumber, x => x.LocalNumber);
        this.AddBirthNotInFutureRule(x => x.DateOfBirth, agencyClock);
        this.AddDeceasedAfterBirthRule(x => x.DateOfBirth, x => x.DeceasedDate);

        // Only a person has these; the pages clear them for a business (NameCreate, NameDetails).
        this.AddPersonOnlyRule(x => x.NameType, x => x.FirstName);
        this.AddPersonOnlyRule(x => x.NameType, x => x.MiddleName);
        this.AddPersonOnlyRule(x => x.NameType, x => x.SuffixId);
        this.AddPersonOnlyRule(x => x.NameType, x => x.SexId);
        this.AddPersonOnlyRule(x => x.NameType, x => x.RaceId);
        this.AddPersonOnlyRule(x => x.NameType, x => x.EthnicityId);
        this.AddPersonOnlyRule(x => x.NameType, x => x.DateOfBirth);
        this.AddPersonOnlyRule(x => x.NameType, x => x.PlaceOfBirth);
        this.AddPersonOnlyRule(x => x.NameType, x => x.HeightInches);
        this.AddPersonOnlyRule(x => x.NameType, x => x.WeightLbs);
        this.AddPersonOnlyRule(x => x.NameType, x => x.HairColorId);
        this.AddPersonOnlyRule(x => x.NameType, x => x.EyeColorId);
        this.AddPersonOnlyRule(x => x.NameType, x => x.SkinToneId);
        this.AddPersonOnlyRule(x => x.NameType, x => x.DriversLicenseNumber);
        this.AddPersonOnlyRule(x => x.NameType, x => x.DriversLicenseStateId);
        this.AddPersonOnlyRule(x => x.NameType, x => x.SocialSecurityNumber);
        this.AddPersonOnlyRule(x => x.NameType, x => x.FbiNumber);
        this.AddPersonOnlyRule(x => x.NameType, x => x.LocalNumber);
        this.AddPersonOnlyRule(x => x.NameType, x => x.IsCitizen);
        this.AddPersonOnlyRule(x => x.NameType, x => x.DeceasedDate);
        this.AddPersonOnlyRule(x => x.NameType, x => x.FingerprintClassification);
        this.AddPersonOnlyRule(x => x.NameType, x => x.ModusOperandi);

        RuleFor(x => x.LastOrBusinessName)
            .NotEmpty().WithMessage("Last name (or business name) is required.")
            .MaximumLength(250).WithMessage("Last/Business name must not exceed 250 characters.");

        RuleFor(x => x.FirstName)
            .MaximumLength(100).WithMessage("First name must not exceed 100 characters.")
            .When(x => x.FirstName != null);

        RuleFor(x => x.MiddleName)
            .MaximumLength(100).WithMessage("Middle name must not exceed 100 characters.")
            .When(x => x.MiddleName != null);

        RuleFor(x => x.DriversLicenseNumber)
            .MaximumLength(50).WithMessage("Driver's license number must not exceed 50 characters.")
            .When(x => x.DriversLicenseNumber != null);

        RuleFor(x => x.PrimaryPhone)
            .MaximumLength(25).WithMessage("Primary phone must not exceed 25 characters.")
            .When(x => x.PrimaryPhone != null);

        RuleFor(x => x.PrimaryPhoneExtension)
            .MaximumLength(10).WithMessage("Primary phone extension must not exceed 10 characters.")
            .When(x => x.PrimaryPhoneExtension != null);

        RuleFor(x => x.WorkPhone)
            .MaximumLength(25).WithMessage("Work phone must not exceed 25 characters.")
            .When(x => x.WorkPhone != null);

        RuleFor(x => x.WorkPhoneExtension)
            .MaximumLength(10).WithMessage("Work phone extension must not exceed 10 characters.")
            .When(x => x.WorkPhoneExtension != null);

        RuleFor(x => x.OtherPhone)
            .MaximumLength(25).WithMessage("Other phone must not exceed 25 characters.")
            .When(x => x.OtherPhone != null);

        RuleFor(x => x.OtherPhoneExtension)
            .MaximumLength(10).WithMessage("Other phone extension must not exceed 10 characters.")
            .When(x => x.OtherPhoneExtension != null);

        RuleFor(x => x.SocialSecurityNumber).ValidSocialSecurityNumber();

        RuleFor(x => x.HeightInches)
            .InclusiveBetween(1, 120).WithMessage("Height must be between 1 and 120 inches.")
            .When(x => x.HeightInches.HasValue);

        RuleFor(x => x.WeightLbs)
            .InclusiveBetween(1, 1000).WithMessage("Weight must be between 1 and 1000 lbs.")
            .When(x => x.WeightLbs.HasValue);

        // Checked as it will be saved: surrounding spaces are trimmed.
        RuleFor(x => x.FingerprintClassification!.Trim())
            .MaximumLength(Name.FingerprintClassificationMaxLength)
                .WithMessage($"Fingerprint classification must not exceed {Name.FingerprintClassificationMaxLength} characters.")
            .Matches("^[A-Za-z0-9]*$").WithMessage("Fingerprint classification may contain only letters and digits.")
            .OverridePropertyName(nameof(UpdateNameDetailsCommand.FingerprintClassification))
            .When(x => !string.IsNullOrWhiteSpace(x.FingerprintClassification));

        RuleFor(x => x.ModusOperandi)
            .MaximumLength(Name.ModusOperandiMaxLength)
                .WithMessage($"Modus operandi must not exceed {Name.ModusOperandiMaxLength} characters.")
            .When(x => x.ModusOperandi != null);

        RuleFor(x => x.IsUnidentified)
            .Equal(false).WithMessage("Only a person can be marked unidentified.")
            .When(x => x.NameType != NameTypes.Person);

        // An organization's earlier name, kept when it is renamed (roadmap 1.13, D6): an organization's only, ending on a day
        // that has come in the agency's zone.
        RuleFor(x => x.KeepPriorNameUntil)
            .Null().WithMessage("Only an organization keeps its earlier name as a prior name when it is renamed.")
            .When(x => x.NameType != NameTypes.Business);
        RuleFor(x => x.KeepPriorNameUntil)
            .Must(until => until is not { } d || d <= DateOnly.FromDateTime(agencyClock.Now))
            .WithMessage("The prior name cannot end on a date that has not come yet.")
            .When(x => x.NameType == NameTypes.Business);

        RuleFor(x => x.NotDuplicateReason)
            .MaximumLength(CreateNameCommand.MaxNotDuplicateReasonLength)
            .WithMessage($"The reason must not exceed {CreateNameCommand.MaxNotDuplicateReasonLength} characters.")
            .When(x => x.NotDuplicateReason != null);

        RuleFor(x => x.ReviewedMatchNameIds)
            .Must(ids => ids!.Count <= 100).WithMessage("Too many reviewed matches.")
            .When(x => x.ReviewedMatchNameIds != null);
    }
}
